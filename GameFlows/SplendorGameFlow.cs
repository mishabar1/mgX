using System;
using System.Collections.Generic;
using System.Linq;
using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // Splendor - 2..4 players, the base game's full rules, a 2D game made for a phone held upright: the others across the
    // top, the nobles, the three rows of cards with their piles, the gem bank, and the viewer's own gems, cards and
    // reserved cards at the bottom. The look is GameContent/games/splendor/ui.css.
    //
    // A turn is one of: take 3 gems of different colours (fewer only when fewer colours are left in the bank), take 2 of
    // one colour (only from a pile of 4 or more), reserve a card - from a row or face down from the top of a pile - and
    // take a gold, or buy a card (a row's or a reserved one; gold stands for any colour). Then: over 10 gems, the player
    // gives back gems of their choice (phase "discard"); a noble whose cards the player now has comes (two or more: the
    // player chooses, phase "noble"). 15 points starts the last round; most points wins, fewest cards breaks a tie.
    //
    // State, in GameData.Attributes: order; phase (play | discard | noble); bank (e#s#r#d#o#g); card:<id> ("tier:bonus:
    // points:e#s#r#d#o") and cardart:<id> for every card (static); row1..3 (the four cards of each row, by slot); deck1..3
    // (the piles' order: hidden); noble:<n>, nobleart:<n>, nobles (those still in play); tok:<seat> (e#s#r#d#o#g),
    // bon:<seat> (the cards' colours), pts:<seat>, nc:<seat> (cards bought), resv:<seat> (reserved cards), blind:<seat>
    // (those of them reserved face down: hidden from the others), nobs:<seat> (nobles won), pending:<seat> (the gems
    // picked, not yet taken), final (the last round), over, winnerIds; ev (counts the moves) and evs ("seat|kind|a|b;..."
    // what the last move did), fresh (the cards that came into the rows with it); aiPlan (hidden).
    public class SplendorGameFlow : BaseGameFlow
    {
        private const int WIN = 15, SEATS = 4, MAX_TOK = 10, MAX_RESV = 3;
        private static readonly string[] GEM = { "e", "s", "r", "d", "o" };   // gold "g" is the sixth count of a tok / bank

        // ============================ the OFFICIAL deck (90 cards) ============================
        // Extracted card-by-card from the PnP set and verified against the official Splendor
        // distribution (each tier/bonus has exactly the official cost classes).
        // Row format: bonus : points : cost e#s#r#d#o : art file.
        private static readonly string[] DECK1 = {
            "d:1:4#0#0#0#0:t1_09.webp","d:0:2#1#1#0#1:t1_10.webp","d:0:2#2#0#0#1:t1_11.webp","d:0:0#1#0#3#1:t1_12.webp",
            "s:0:0#0#0#1#2:t1_13.webp","s:0:0#0#0#0#3:t1_14.webp","s:0:1#0#1#1#1:t1_15.webp","s:0:2#0#0#0#2:t1_16.webp",
            "s:1:0#0#4#0#0:t1_17.webp","s:0:1#0#2#1#1:t1_18.webp","e:0:0#1#0#2#0:t1_19.webp","e:0:0#0#3#0#0:t1_20.webp",
            "e:0:0#1#1#1#1:t1_21.webp","s:0:2#0#2#1#0:t1_22.webp","s:0:3#1#1#0#0:t1_23.webp","e:0:0#2#2#0#0:t1_24.webp",
            "e:1:0#0#0#0#4:t1_25.webp","e:0:0#1#1#1#2:t1_26.webp","e:0:0#1#2#0#2:t1_27.webp","e:0:1#3#0#1#0:t1_28.webp",
            "r:0:1#2#0#0#0:t1_29.webp","r:0:0#0#0#3#0:t1_30.webp","r:0:1#1#0#1#1:t1_31.webp","r:0:0#0#2#2#0:t1_32.webp",
            "r:1:0#0#0#4#0:t1_33.webp","r:0:1#1#0#2#1:t1_34.webp","r:0:1#0#0#2#2:t1_35.webp","r:0:0#0#1#1#3:t1_36.webp",
            "o:0:2#0#1#0#0:t1_37.webp","o:0:3#0#0#0#0:t1_38.webp","o:0:1#1#1#1#0:t1_39.webp","o:0:2#0#0#2#0:t1_40.webp",
            "o:1:0#4#0#0#0:t1_41.webp","o:0:1#2#1#1#0:t1_42.webp","o:0:0#2#1#2#0:t1_43.webp","o:0:1#0#3#0#1:t1_44.webp",
            "d:0:0#3#0#0#0:t1_45.webp","d:0:0#0#2#0#1:t1_46.webp","d:0:1#1#1#0#1:t1_47.webp","d:0:0#2#0#0#2:t1_48.webp",
        };
        private static readonly string[] DECK2 = {
            "o:2:5#0#3#0#0:t2_09.webp","d:2:0#0#5#0#0:t2_10.webp","d:3:0#0#0#6#0:t2_11.webp","d:1:0#3#3#2#0:t2_12.webp",
            "d:2:1#0#4#0#2:t2_13.webp","d:1:3#0#2#0#2:t2_14.webp","s:3:6#0#0#0#0:t2_15.webp","s:2:5#0#0#0#0:t2_16.webp",
            "d:2:0#0#5#0#3:t2_17.webp","s:1:0#3#0#2#2:t2_18.webp","s:1:2#0#3#3#0:t2_19.webp","s:2:0#2#0#4#1:t2_20.webp",
            "s:2:3#5#0#0#0:t2_21.webp","e:2:5#0#0#0#0:t2_22.webp","e:3:6#0#0#0#0:t2_23.webp","e:1:0#3#0#2#2:t2_24.webp",
            "e:1:2#0#3#3#0:t2_25.webp","e:2:0#2#0#4#1:t2_26.webp","e:2:3#5#0#0#0:t2_27.webp","r:2:0#0#0#0#5:t2_28.webp",
            "r:3:0#0#6#0#0:t2_29.webp","r:1:0#0#2#2#3:t2_30.webp","r:2:2#4#0#1#0:t2_31.webp","r:1:0#3#2#0#3:t2_32.webp",
            "r:2:0#0#0#3#5:t2_33.webp","o:2:0#0#0#0#5:t2_34.webp","o:3:0#0#0#0#6:t2_35.webp","o:1:2#2#0#3#0:t2_36.webp",
            "o:2:4#1#2#0#0:t2_37.webp","o:1:3#0#0#3#2:t2_38.webp",
        };
        private static readonly string[] DECK3 = {
            "d:3:3#3#5#0#3:t3_09.webp","s:5:0#3#0#7#0:t3_10.webp","e:4:3#6#0#3#0:t3_11.webp","d:4:0#0#0#0#7:t3_12.webp",
            "d:5:0#0#0#3#7:t3_13.webp","d:4:0#0#3#3#6:t3_14.webp","s:4:0#0#0#7#0:t3_15.webp","s:4:0#3#0#6#3:t3_16.webp",
            "r:3:3#5#0#3#3:t3_17.webp","s:3:3#0#3#3#5:t3_18.webp","e:4:0#7#0#0#0:t3_19.webp","e:3:0#3#3#5#3:t3_20.webp",
            "e:5:3#7#0#0#0:t3_21.webp","r:4:7#0#0#0#0:t3_22.webp","r:5:7#0#3#0#0:t3_23.webp","r:4:6#3#3#0#0:t3_24.webp",
            "o:4:0#0#7#0#0:t3_25.webp","o:5:0#0#7#0#3:t3_26.webp","o:4:3#0#6#0#3:t3_27.webp","o:3:5#3#3#3#0:t3_28.webp",
        };
        // the 10 official nobles: requirement e#s#r#d#o : art file (all give 3 points)
        private static readonly string[] NOBLES = {
            "0#0#0#4#4:n0.webp","0#3#0#3#3:n1.webp","0#4#0#4#0:n2.webp","0#0#3#3#3:n3.webp","3#0#3#0#3:n4.webp",
            "3#3#0#3#0:n5.webp","3#3#3#0#0:n6.webp","4#0#4#0#0:n7.webp","0#0#4#0#4:n8.webp","4#4#0#0#0:n9.webp",
        };

        public override int MinPlayers => 2;
        public override string? Css => "splendor/ui.css";

        // The order of the piles, a card reserved face down (to the others), and a bot's plan are nobody else's to see.
        public override bool HasHiddenInfo => true;
        public override void RedactFor(GameData view, string? userId)
        {
            RedactAllKeys(view, new[] { "deck1", "deck2", "deck3", "aiPlan" });
            if (view.Attributes.ContainsKey("over")) return;   // the end shows everything
            var mine = SeatIdsOf(view, userId);
            foreach (var k in view.Attributes.Keys.Where(k => k.StartsWith("blind:")).ToList())
            {
                string seat = k.Substring(6);
                if (mine.Contains(seat)) continue;
                var blind = view.Attributes[k].Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                view.Attributes["resv:" + seat] = string.Join(",", view.Attributes.GetValueOrDefault("resv:" + seat, "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(id => blind.Contains(id) ? "x" + TierOf(id) : id));
                view.Attributes.Remove(k);
            }
        }

        public SplendorGameFlow(GameData gameData) : base(gameData) { gameData.GameType = GameTypeEnum.SPLENDOR; }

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
            int n = seats.Count;
            foreach (var k in a.Keys.Where(k => k.Contains(':') && !k.StartsWith("opt:")).ToList()) a.Remove(k);
            foreach (var k in new[] { "over", "final", "winnerIds", "ev", "evs", "fresh", "aiPlan" }) a.Remove(k);
            a["order"] = string.Join(",", seats);
            a["phase"] = "play";
            GameData.CurrentTurnId = seats[0];
            int each = n <= 2 ? 4 : n == 3 ? 5 : 7;
            SetInts("bank", new[] { each, each, each, each, each, 5 });
            foreach (var (tier, rows) in new[] { (1, DECK1), (2, DECK2), (3, DECK3) })
            {
                var ids = new List<string>();
                for (int i = 0; i < rows.Length; i++)
                {
                    var f = rows[i].Split(':');   // bonus : points : cost : art
                    string id = $"k{tier}_{i}";
                    a["card:" + id] = $"{tier}:{f[0]}:{f[1]}:{f[2]}";
                    a["cardart:" + id] = f[3];
                    ids.Add(id);
                }
                Shuffle(ids, rnd);
                a["row" + tier] = string.Join(",", ids.Take(4));
                a["deck" + tier] = string.Join(",", ids.Skip(4));
            }
            var nobles = NOBLES.ToList();
            Shuffle(nobles, rnd);
            var active = nobles.Take(n + 1).ToList();   // one more noble than players
            for (int i = 0; i < active.Count; i++)
            {
                var f = active[i].Split(':');
                a["noble:n" + i] = "3:" + f[0];
                a["nobleart:n" + i] = f[1];
            }
            a["nobles"] = string.Join(",", Enumerable.Range(0, active.Count).Select(i => "n" + i));
            foreach (var s in seats)
            {
                SetInts("tok:" + s, new int[6]);
                SetInts("bon:" + s, new int[5]);
                a["pts:" + s] = "0"; a["nc:" + s] = "0"; a["resv:" + s] = ""; a["blind:" + s] = ""; a["nobs:" + s] = "";
            }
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
            if (!Over) return "";
            var w = ListAttr("winnerIds");
            if (w.Count == 0) return "";
            int best = Pts(w[0]);
            if (w.Count == 1) return T(lang, $"{Name(w[0])} wins with {best} points!", $"{Name(w[0])} побеждает: {best} очков!", $"{Name(w[0])} ניצח עם {best} נקודות!");
            string names = string.Join(", ", w.Select(Name));
            return T(lang, $"A tie at {best} points: {names}", $"Ничья, по {best} очков: {names}", $"תיקו ב-{best} נקודות: {names}");
        }

        // ============================ player actions ============================
        private static string Arg(ExecuteActionData d, string key) => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";

        /// <summary>Pick a gem of the bank (args color): again on the only one picked takes two of it (a pile of 4+), else puts it back.</summary>
        [GameAction] public async Task PickGem(ExecuteActionData d) { DoPick(d.Player!.Id, Arg(d, "color")); await Task.CompletedTask; }
        [GameAction] public async Task ClearPick(ExecuteActionData d) { if (Can(d.Player!.Id, "play")) GameData.Attributes.Remove("pending:" + d.Player!.Id); await Task.CompletedTask; }
        [GameAction] public async Task TakeGems(ExecuteActionData d) { Move(() => DoTake(d.Player!.Id)); await Task.CompletedTask; }
        /// <summary>Buy a card of a row or one of the player's reserved cards (args card).</summary>
        [GameAction] public async Task Buy(ExecuteActionData d) { Move(() => DoBuy(d.Player!.Id, Arg(d, "card"))); await Task.CompletedTask; }
        /// <summary>Reserve a card of a row (args card).</summary>
        [GameAction] public async Task Reserve(ExecuteActionData d) { Move(() => DoReserve(d.Player!.Id, Arg(d, "card"))); await Task.CompletedTask; }
        /// <summary>Reserve the top card of a pile, face down (args tier).</summary>
        [GameAction] public async Task ReserveTop(ExecuteActionData d) { Move(() => DoReserveTop(d.Player!.Id, Arg(d, "tier"))); await Task.CompletedTask; }
        /// <summary>Over 10 gems: give one back (args color).</summary>
        [GameAction] public async Task ReturnGem(ExecuteActionData d) { Move(() => DoReturn(d.Player!.Id, Arg(d, "color"))); await Task.CompletedTask; }
        /// <summary>Two nobles or more may come: the one the player wants (args noble).</summary>
        [GameAction] public async Task ChooseNoble(ExecuteActionData d) { Move(() => DoNoble(d.Player!.Id, Arg(d, "noble"))); await Task.CompletedTask; }
        /// <summary>Nothing at all can be done (no gem to take, no card to pay for, nothing to reserve): the turn passes.</summary>
        [GameAction] public async Task PassTurn(ExecuteActionData d) { Move(() => DoPass(d.Player!.Id)); await Task.CompletedTask; }

        private void DoPass(string seat)
        {
            if (!Can(seat, "play") || CanDoAnything(seat)) return;
            Ev(seat, "pass");
            EndTurn(seat);
        }

        private bool CanDoAnything(string seat)
            => ThreeOrLess() > 0
            || Rows().Concat(ResvList(seat)).Any(id => Payment(seat, id) != null)
            || ResvList(seat).Count < MAX_RESV && (Rows().Count > 0 || Enumerable.Range(1, 3).Any(t => ListAttr("deck" + t).Count > 0));

        private bool Over => GameData.Attributes.ContainsKey("over");
        private string Phase => GameData.Attributes.GetValueOrDefault("phase", "play");
        private bool Can(string seat, string phase) => seat == GameData.CurrentTurnId && !Over && Phase == phase;

        // What a move did, for the screens: collected while it runs, then one new count (their animations play again).
        private List<string> moveEvs = new();
        private List<string> moveFresh = new();
        private void Move(Action act)
        {
            moveEvs = new(); moveFresh = new();
            act();
            if (moveEvs.Count == 0) return;
            var a = GameData.Attributes;
            a["ev"] = (int.TryParse(a.GetValueOrDefault("ev", "0"), out var n) ? n + 1 : 1).ToString();
            a["evs"] = string.Join(";", moveEvs);
            a["fresh"] = string.Join(",", moveFresh);
        }
        private void Ev(string seat, string kind, string x = "", string y = "") => moveEvs.Add(string.Join("|", seat, kind, x, y));

        /// <summary>How many gems a take of different colours must be: 3, or as many colours as the bank has left.</summary>
        private int ThreeOrLess() => Math.Min(3, Ints("bank").Take(5).Count(v => v > 0));

        /// <summary>The picked gems may be taken now.</summary>
        private bool TakeReady(string seat)
        {
            var p = Pending(seat);
            if (p.Count == 2 && p[0] == p[1]) return true;
            return p.Count > 0 && p.Distinct().Count() == p.Count && p.Count == ThreeOrLess();
        }

        private void DoPick(string seat, string color)
        {
            if (!Can(seat, "play") || Array.IndexOf(GEM, color) < 0) return;
            var bank = Ints("bank");
            var p = Pending(seat);
            if (p.Contains(color))
            {
                if (p.Count == 1 && bank[Idx(color)] >= 4) p.Add(color);   // the same again: two of it
                else p.RemoveAll(c => c == color);                           // else it goes back
            }
            else
            {
                if (bank[Idx(color)] <= 0) return;
                if (p.Count == 2 && p[0] == p[1]) p.Clear();               // from two of one to a new colour
                if (p.Count >= 3) return;
                p.Add(color);
            }
            SetList("pending:" + seat, p);
        }

        private void DoTake(string seat)
        {
            if (!Can(seat, "play") || !TakeReady(seat)) return;
            var p = Pending(seat);
            GameData.Attributes.Remove("pending:" + seat);
            var bank = Ints("bank"); var tok = Ints("tok:" + seat);
            foreach (var c in p) { bank[Idx(c)]--; tok[Idx(c)]++; }
            SetInts("bank", bank); SetInts("tok:" + seat, tok);
            Ev(seat, "take", string.Join(",", p));
            AfterMove(seat);
        }

        private void DoReserve(string seat, string card)
        {
            if (!Can(seat, "play") || ResvList(seat).Count >= MAX_RESV || Card(card) == null || RowSlot(card) < 0) return;
            ReplaceInRow(card);
            Reserved(seat, card, false);
            Ev(seat, "reserve", card);
            AfterMove(seat);
        }

        private void DoReserveTop(string seat, string tierArg)
        {
            if (!Can(seat, "play") || ResvList(seat).Count >= MAX_RESV || !int.TryParse(tierArg, out var tier) || tier < 1 || tier > 3) return;
            var deck = ListAttr("deck" + tier);
            if (deck.Count == 0) return;
            string card = deck[0];
            deck.RemoveAt(0);
            SetList("deck" + tier, deck);
            Reserved(seat, card, true);
            Ev(seat, "reservetop", tier.ToString());
            AfterMove(seat);
        }

        private void Reserved(string seat, string card, bool blind)
        {
            GameData.Attributes.Remove("pending:" + seat);
            var r = ResvList(seat); r.Add(card); SetList("resv:" + seat, r);
            if (blind) { var b = ListAttr("blind:" + seat); b.Add(card); SetList("blind:" + seat, b); }
            var bank = Ints("bank");
            if (bank[5] > 0) { bank[5]--; var tok = Ints("tok:" + seat); tok[5]++; SetInts("tok:" + seat, tok); SetInts("bank", bank); }
        }

        private void DoBuy(string seat, string id)
        {
            if (!Can(seat, "play") || Card(id) is not { } def) return;
            bool reserved = ResvList(seat).Contains(id);
            if (!reserved && RowSlot(id) < 0) return;
            var pay = Payment(seat, id);
            if (pay == null) return;
            var tok = Ints("tok:" + seat); var bon = Ints("bon:" + seat); var bank = Ints("bank");
            for (int c = 0; c < 6; c++) { tok[c] -= pay[c]; bank[c] += pay[c]; }
            bon[Idx(def.bonus)]++;
            SetInts("tok:" + seat, tok); SetInts("bon:" + seat, bon); SetInts("bank", bank);
            var a = GameData.Attributes;
            a["pts:" + seat] = (Pts(seat) + def.points).ToString();
            a["nc:" + seat] = (Cards(seat) + 1).ToString();
            a.Remove("pending:" + seat);
            if (reserved)
            {
                var r = ResvList(seat); r.Remove(id); SetList("resv:" + seat, r);
                var b = ListAttr("blind:" + seat); b.Remove(id); SetList("blind:" + seat, b);
            }
            else ReplaceInRow(id);
            Ev(seat, "buy", id, def.points.ToString());
            AfterMove(seat);
        }

        private void DoReturn(string seat, string color)
        {
            if (!Can(seat, "discard")) return;
            int i = color == "g" ? 5 : Idx(color);
            var tok = Ints("tok:" + seat);
            if (i < 0 || tok[i] <= 0) return;
            var bank = Ints("bank");
            tok[i]--; bank[i]++;
            SetInts("tok:" + seat, tok); SetInts("bank", bank);
            Ev(seat, "return", color);
            if (tok.Sum() <= MAX_TOK) { GameData.Attributes["phase"] = "play"; Nobles(seat); }
        }

        private void DoNoble(string seat, string noble)
        {
            if (!Can(seat, "noble") || !NoblesFor(seat).Contains(noble)) return;
            WinNoble(seat, noble);
            EndTurn(seat);
        }

        /// <summary>After the move itself: too many gems to give back, then the nobles, then the next player.</summary>
        private void AfterMove(string seat)
        {
            if (Ints("tok:" + seat).Sum() > MAX_TOK) { GameData.Attributes["phase"] = "discard"; return; }
            Nobles(seat);
        }

        private void Nobles(string seat)
        {
            var can = NoblesFor(seat);
            if (can.Count > 1) { GameData.Attributes["phase"] = "noble"; return; }
            if (can.Count == 1) WinNoble(seat, can[0]);
            EndTurn(seat);
        }

        private List<string> NoblesFor(string seat)
        {
            var bon = Ints("bon:" + seat);
            return ListAttr("nobles").Where(n => Enumerable.Range(0, 5).All(c => bon[c] >= Noble(n).req[c])).ToList();
        }

        private void WinNoble(string seat, string noble)
        {
            var ns = ListAttr("nobles"); ns.Remove(noble); SetList("nobles", ns);
            var mine = ListAttr("nobs:" + seat); mine.Add(noble); SetList("nobs:" + seat, mine);
            GameData.Attributes["pts:" + seat] = (Pts(seat) + Noble(noble).pts).ToString();
            Ev(seat, "noble", noble);
        }

        private void EndTurn(string seat)
        {
            var a = GameData.Attributes;
            a["phase"] = "play";
            if (Pts(seat) >= WIN && !a.ContainsKey("final")) { a["final"] = "1"; Ev(seat, "final"); }
            var order = ListAttr("order");
            string next = order[(order.IndexOf(seat) + 1) % order.Count];
            GameData.CurrentTurnId = next;
            if (a.ContainsKey("final") && next == order[0]) EndNow();
        }

        private void EndNow()
        {
            var order = ListAttr("order");
            int best = order.Max(Pts);
            var top = order.Where(s => Pts(s) == best).ToList();
            if (top.Count > 1) { int few = top.Min(Cards); top = top.Where(s => Cards(s) == few).ToList(); }   // fewest cards breaks a tie
            GameData.Attributes["over"] = "1";
            GameData.Attributes["winnerIds"] = string.Join(",", top);
        }

        /// <summary>What the card costs this player, gem by gem and gold (e,s,r,d,o,g); null when they cannot pay.</summary>
        private int[]? Payment(string seat, string id)
        {
            if (Card(id) is not { } def) return null;
            var tok = Ints("tok:" + seat); var bon = Ints("bon:" + seat);
            var pay = new int[6];
            for (int c = 0; c < 5; c++)
            {
                int need = Math.Max(0, def.cost[c] - bon[c]);
                pay[c] = Math.Min(need, tok[c]);
                pay[5] += need - pay[c];
            }
            return pay[5] <= tok[5] ? pay : null;
        }

        // ============================ the bot ============================
        // It buys the best card it can; else it picks a target - the card worth most for the gems it still lacks - and
        // takes the gems the target needs (two of one when that is all it needs), or reserves it when no gem helps.
        // Over ten gems, it gives back what its target needs least. Of two nobles, the first.
        public override bool IsAITurn(PlayerData player) => player.Id == GameData.CurrentTurnId && !Over;

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            await Task.CompletedTask;
            string seat = player.Id;
            if (!IsAITurn(player)) return false;
            if (Phase == "noble") { Move(() => DoNoble(seat, NoblesFor(seat)[0])); return true; }
            if (Phase == "discard")
            {
                var target = Target(seat);
                var tok = Ints("tok:" + seat);
                var lack = target == null ? new int[5] : Lack(seat, target);
                int give = Enumerable.Range(0, 6).Where(c => tok[c] > 0).OrderBy(c => c == 5 ? 99 : lack[c]).ThenByDescending(c => tok[c]).First();
                Move(() => DoReturn(seat, give == 5 ? "g" : GEM[give]));
                return true;
            }
            Move(() => BotMove(seat, rnd));
            return true;
        }

        private double Worth(string seat, string id)
        {
            var def = Card(id)!;
            var bon = Ints("bon:" + seat);
            double nobles = ListAttr("nobles").Count(n => Noble(n).req[Idx(def.bonus)] > bon[Idx(def.bonus)]);
            return def.points * 3 + nobles + 1;
        }

        private int[] Lack(string seat, string id)
        {
            var def = Card(id)!; var tok = Ints("tok:" + seat); var bon = Ints("bon:" + seat);
            return Enumerable.Range(0, 5).Select(c => Math.Max(0, def.cost[c] - bon[c] - tok[c])).ToArray();
        }

        private string? Target(string seat)
            => Rows().Concat(ResvList(seat)).Where(id => Card(id) != null)
                .OrderByDescending(id => Worth(seat, id) / (1 + Math.Max(0, Lack(seat, id).Sum() - Ints("tok:" + seat)[5]))).FirstOrDefault();

        private void BotMove(string seat, Random rnd)
        {
            var buy = Rows().Concat(ResvList(seat)).Where(id => Payment(seat, id) != null)
                .OrderByDescending(id => Worth(seat, id)).ThenBy(id => Card(id)!.cost.Sum()).FirstOrDefault();
            if (buy != null) { DoBuy(seat, buy); return; }
            var bank = Ints("bank");
            var target = Target(seat);
            var lack = target == null ? new int[5] : Lack(seat, target);
            var a = GameData.Attributes;
            a.Remove("pending:" + seat);
            var needed = Enumerable.Range(0, 5).Where(c => lack[c] > 0 && bank[c] > 0).OrderByDescending(c => lack[c]).ToList();
            if (needed.Count == 1 && lack[needed[0]] >= 2 && bank[needed[0]] >= 4)
            {
                SetList("pending:" + seat, new() { GEM[needed[0]], GEM[needed[0]] });
                DoTake(seat);
                return;
            }
            int want = ThreeOrLess();
            if (want > 0 && (needed.Count > 0 || target == null || ResvList(seat).Count >= MAX_RESV || rnd.NextDouble() < 0.7))
            {
                var pick = needed.Concat(Enumerable.Range(0, 5).Where(c => bank[c] > 0 && !needed.Contains(c)).OrderByDescending(c => bank[c])).Take(want);
                SetList("pending:" + seat, pick.Select(c => GEM[c]).ToList());
                DoTake(seat);
                return;
            }
            if (ResvList(seat).Count < MAX_RESV)
            {
                if (target != null && RowSlot(target) >= 0) { DoReserve(seat, target); return; }
                var tier = Enumerable.Range(1, 3).Reverse().FirstOrDefault(t => ListAttr("deck" + t).Count > 0);
                if (tier > 0) { DoReserveTop(seat, tier.ToString()); return; }
            }
            DoPass(seat);   // nothing at all can be done: the turn passes
        }

        // ============================ helpers ============================
        private class CardDef { public int tier; public string bonus = "e"; public int points; public int[] cost = new int[5]; }
        private CardDef? Card(string id)
        {
            var s = GameData.Attributes.GetValueOrDefault("card:" + id, "");
            if (s == "") return null;
            var p = s.Split(':');
            return new CardDef { tier = int.Parse(p[0]), bonus = p[1], points = int.Parse(p[2]), cost = p[3].Split('#').Select(int.Parse).ToArray() };
        }
        private static int TierOf(string id) => id.Length > 1 && char.IsDigit(id[1]) ? id[1] - '0' : 1;
        private (int pts, int[] req) Noble(string n)
        {
            var p = GameData.Attributes.GetValueOrDefault("noble:" + n, "3:0#0#0#0#0").Split(':');
            return (int.Parse(p[0]), p[1].Split('#').Select(int.Parse).ToArray());
        }
        private static int Idx(string c) => Array.IndexOf(GEM, c);
        private int[] Ints(string key) => GameData.Attributes.GetValueOrDefault(key, "").Split('#', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
        private void SetInts(string key, int[] v) => GameData.Attributes[key] = string.Join("#", v);
        private List<string> ListAttr(string key) => GameData.Attributes.GetValueOrDefault(key, "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        private void SetList(string key, List<string> v) => GameData.Attributes[key] = string.Join(",", v);
        private List<string> ResvList(string seat) => ListAttr("resv:" + seat);
        private List<string> Pending(string seat) => ListAttr("pending:" + seat);
        private int Pts(string seat) => int.TryParse(GameData.Attributes.GetValueOrDefault("pts:" + seat, "0"), out var v) ? v : 0;
        private int Cards(string seat) => int.TryParse(GameData.Attributes.GetValueOrDefault("nc:" + seat, "0"), out var v) ? v : 0;
        private List<string> Rows() => ListAttr("row3").Concat(ListAttr("row2")).Concat(ListAttr("row1")).Where(id => id != "-").ToList();
        private int RowSlot(string id) => ListAttr("row" + TierOf(id)).IndexOf(id);
        /// <summary>A card leaves its row: the top card of the pile takes its place (the same slot); none left, the slot stays empty.</summary>
        private void ReplaceInRow(string id)
        {
            int tier = TierOf(id);
            var row = ListAttr("row" + tier);
            int i = row.IndexOf(id);
            var deck = ListAttr("deck" + tier);
            if (deck.Count > 0) { row[i] = deck[0]; deck.RemoveAt(0); SetList("deck" + tier, deck); moveFresh.Add(row[i]); }
            else row[i] = "-";
            SetList("row" + tier, row);
        }
        private string Name(string seat) { var p = GameData.Players.Find(x => x.Id == seat); return p != null ? PlayerDisplayName(p) : "?"; }
        private static void Shuffle<T>(List<T> l, Random r) { for (int i = l.Count - 1; i > 0; i--) { int j = r.Next(i + 1); (l[i], l[j]) = (l[j], l[i]); } }
        private string Art(string id) => $"splendor/cards/{GameData.Attributes.GetValueOrDefault("cardart:" + id, "")}";
        private static string CardBack(int tier) => $"splendor/cards/back_t{tier}.webp";
        private static string Tok(int c) => $"splendor/tok_{(c == 5 ? "g" : GEM[c])}.webp";

        // =====================================================================================
        // THE SCREEN. One viewer's whole screen, in their language, for a phone held upright: the others (a tap opens what
        // they have), the nobles, the rows with their piles (a tap on a card opens it big, to buy or reserve; on a pile, to
        // reserve its top card), the bank (a tap picks a gem), the viewer's own gems, cards and reserved cards, and what to do.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly SplendorGameFlow g;
            private readonly List<UiNode> pops = new();

            public Ui(SplendorGameFlow flow, string? userId, string lang)
                : base(flow, userId, lang, flow.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList()) { g = flow; }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Splendor", "Сплендор", "ספלנדור"),
                "begin" => L("Start the game", "Начать игру", "התחל משחק"),
                _ => key,
            };

            private static readonly string[] COLOR = { "e", "s", "r", "d", "o", "g" };
            private bool Mine => me != null && me == g.GameData.CurrentTurnId && !g.Over;
            private string Who(string seat) => seat == me ? L("You", "Вы", "אתה") : Name(seat);

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui sp", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                var frame = B("ui-frame sp-frame", null, Top(), Others(), Board(), Bank(), Me(), Act(), Voice());
                frame.Add(B("sp-pops", null, pops.ToArray()));
                return new List<UiNode> { B("ui sp", null, frame) };
            }

            // the top line: the way back, the last round, the TV
            protected override UiNode Top(bool score = true)
            {
                var top = B("ui-top sp-top", null, Back(), Tv());
                if (score && g.GameData.Attributes.ContainsKey("final") && !g.Over)
                    top.Add(UiNode.T("sp-final", L("Last round!", "Последний круг!", "סיבוב אחרון!")));
                return top;
            }

            // ---- what a player has: for each colour the cards (a square) and the gems (a disc); gold; points ----
            private UiNode Wealth(string seat, string cls)
            {
                var tok = g.Ints("tok:" + seat); var bon = g.Ints("bon:" + seat);
                var row = B("sp-wealth " + cls);
                for (int c = 0; c < 6; c++)
                    row.Add(B("sp-w c-" + COLOR[c] + (c < 5 && bon[c] + tok[c] == 0 || c == 5 && tok[5] == 0 ? " none" : ""), null,
                        c < 5 ? UiNode.T("sp-bon", bon[c].ToString()) : null,
                        UiNode.T("sp-tok", tok[c].ToString())));
                return row;
            }

            private UiNode Reserved(string seat, bool mine)
            {
                var blind = g.ListAttr("blind:" + seat).ToHashSet();
                var row = B("sp-resv");
                foreach (var id in g.ResvList(seat))
                {
                    bool hidden = !mine && blind.Contains(id) && !g.Over;
                    if (mine)
                    {
                        var b = Btn("sp-card small" + (g.Payment(seat, id) != null && Mine ? " can" : ""), "", null).Toggles("res-" + id);
                        b.Text = null; b.Url = g.Art(id);
                        row.Add(b);
                        pops.Add(CardSheet("res-" + id, id, true));
                    }
                    else row.Add(UiNode.Img("sp-card small", hidden ? CardBack(TierOf(id)) : g.Art(id)));
                }
                return row;
            }

            // ---- the others: a chip each (points, what they have); a tap opens it all ----
            private UiNode Others()
            {
                var order = g.ListAttr("order");
                int k = me != null ? order.IndexOf(me) : -1;
                var ids = Enumerable.Range(1, order.Count - (k >= 0 ? 1 : 0)).Select(i => order[(k + i + order.Count) % order.Count]).ToList();
                var box = B("sp-opps n" + ids.Count);
                foreach (var id in ids)
                {
                    bool turn = !g.Over && id == g.GameData.CurrentTurnId;
                    var chip = me != null ? Btn("sp-opp" + (turn ? " turn" : ""), "", null).Toggles("opp-" + id) : B("sp-opp" + (turn ? " turn" : ""));   // a watcher (a TV) presses nothing
                    chip.Text = null;
                    chip.Add(B("sp-opp-head", null, Av(id), UiNode.T("sp-opp-n", Name(id)), UiNode.T("sp-pts", g.Pts(id).ToString())),
                        Wealth(id, "tiny"),
                        B("sp-opp-more", null,
                            g.ResvList(id).Count > 0 ? UiNode.T("sp-more resv", "▮" + g.ResvList(id).Count) : null,
                            g.ListAttr("nobs:" + id).Count > 0 ? UiNode.T("sp-more nob", "♛" + g.ListAttr("nobs:" + id).Count) : null));
                    box.Add(chip);
                    if (me == null) continue;
                    string pid = "opp-" + id;
                    pops.Add(B("ui-pop sp-sheet", null, B("ui-sheet", null, Close(pid),
                        B("sp-sheet-head", null, Av(id), UiNode.T("ui-h1", Name(id)), UiNode.T("sp-pts big", g.Pts(id) + " " + L("pts", "очк.", "נק׳"))),
                        Wealth(id, "big"),
                        Label(L("Reserved", "Зарезервировано", "שמורים")), Reserved(id, false),
                        Label(L("Nobles", "Знать", "אצילים")),
                        B("sp-nobles small", null, g.ListAttr("nobs:" + id).Select(n => (UiNode?)UiNode.Img("sp-noble", "splendor/nobles/" + g.GameData.Attributes.GetValueOrDefault("nobleart:" + n, ""))).ToArray()))).SetId(pid));
                }
                return box;
            }

            // ---- the middle: the nobles, the three rows with their piles, and what the last move did ----
            private UiNode Board()
            {
                var a = g.GameData.Attributes;
                var board = B("sp-board");
                board.Add(B("sp-nobles", null, g.ListAttr("nobles").Select(n => (UiNode?)UiNode.Img("sp-noble", "splendor/nobles/" + a.GetValueOrDefault("nobleart:" + n, ""))).ToArray()));
                string parity = int.TryParse(a.GetValueOrDefault("ev", "0"), out var ev) && ev % 2 == 0 ? " a" : " b";
                var fresh = g.ListAttr("fresh").ToHashSet();
                bool play = Mine && g.Phase == "play";
                bool canReserve = play && g.ResvList(me!).Count < MAX_RESV;
                for (int tier = 3; tier >= 1; tier--)
                {
                    var row = B("sp-row t" + tier);
                    int left = g.ListAttr("deck" + tier).Count;
                    UiNode pile;
                    if (left > 0 && canReserve)
                    {
                        pile = Btn("sp-pile", "", null).Toggles("pile-" + tier);
                        pile.Text = null;
                        pops.Add(B("ui-pop sp-sheet", null, B("ui-sheet", null, Close("pile-" + tier),
                            UiNode.Img("sp-big", CardBack(tier)),
                            UiNode.T("ui-p", L("Reserve the top card of this pile, face down: only you will see it.", "Зарезервировать верхнюю карту колоды втёмную: её увидите только вы.", "לשמור את הקלף העליון בערימה, סגור: רק אתה תראה אותו.")),
                            Btn("ui-btn primary", L("Reserve it", "Зарезервировать", "שמור") + GoldNote(), nameof(ReserveTop), new() { { "tier", tier.ToString() } }))).SetId("pile-" + tier));
                    }
                    else pile = B("sp-pile" + (left == 0 ? " empty" : ""));
                    pile.Add(left > 0 ? UiNode.Img("", CardBack(tier)) : null, UiNode.T("sp-left", left.ToString()));
                    row.Add(pile);
                    foreach (var id in g.ListAttr("row" + tier))
                    {
                        if (id == "-") { row.Add(B("sp-card empty")); continue; }
                        bool can = play && g.Payment(me!, id) != null;
                        if (me == null) { row.Add(UiNode.Img("sp-card", g.Art(id) ) ); continue; }   // a watcher: the picture only
                        var card = Btn("sp-card" + (can ? " can" : "") + (fresh.Contains(id) ? " fresh" + parity : ""), "", null).Toggles("row-" + id);
                        card.Text = null;
                        card.Url = g.Art(id);
                        row.Add(card);
                        pops.Add(CardSheet("row-" + id, id, false));
                    }
                    board.Add(row);
                }
                board.Add(Toast(parity));
                return board;
            }

            private string GoldNote() => g.Ints("bank")[5] > 0 ? L(" (+1 gold)", " (+1 золото)", " (+1 זהב)") : "";

            // a card, big: what it costs this player, Buy, and Reserve (a row's card)
            private UiNode CardSheet(string pid, string id, bool reserved)
            {
                var sheet = B("ui-sheet", null, Close(pid), UiNode.Img("sp-big", g.Art(id)));
                if (Mine && g.Phase == "play")
                {
                    var pay = g.Payment(me!, id);
                    if (pay == null) sheet.Add(UiNode.T("sp-pay no", L("You cannot pay for it yet.", "Пока не по карману.", "עוד אין לך במה לשלם.")));
                    else if (pay.Sum() == 0) sheet.Add(UiNode.T("sp-pay", L("Your cards pay for it all: it is free.", "Ваши карты оплачивают всё: бесплатно.", "הקלפים שלך משלמים הכול: בחינם.")));
                    else
                    {
                        var box = B("sp-pay", null, UiNode.T("", L("You pay", "Вы платите", "אתה משלם")));
                        for (int c = 0; c < 6; c++) if (pay[c] > 0) box.Add(B("sp-paygem", null, UiNode.Img("", Tok(c)), UiNode.T("", "×" + pay[c])));
                        sheet.Add(box);
                    }
                    sheet.Add(Btn("ui-btn primary", L("Buy", "Купить", "קנה"), nameof(Buy), new() { { "card", id } }, pay == null));
                    if (!reserved && g.ResvList(me!).Count < MAX_RESV)
                        sheet.Add(Btn("ui-btn", L("Reserve", "Зарезервировать", "שמור") + GoldNote(), nameof(Reserve), new() { { "card", id } }));
                }
                return B("ui-pop sp-sheet sp-cardsheet", null, sheet).SetId(pid);
            }

            // what the last move did: a line over the rows, with its gems or card
            private UiNode Toast(string parity)
            {
                var a = g.GameData.Attributes;
                var evs = a.GetValueOrDefault("evs", "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split('|')).Where(e => e.Length == 4).ToList();
                var toast = B("sp-toast" + (evs.Count > 0 ? parity : ""));
                foreach (var e in evs)
                {
                    string who = Who(e[0]);
                    var line = B("sp-toast-line " + e[1]);
                    switch (e[1])
                    {
                        case "take":
                            line.Add(UiNode.T("", L($"{who} took", $"{who}: взято", $"{who} לקח")));
                            foreach (var c in e[2].Split(',')) line.Add(UiNode.Img("sp-tgem", Tok(Array.IndexOf(COLOR, c))));
                            break;
                        case "buy":
                            line.Add(UiNode.T("", L($"{who} bought", $"{who} купил", $"{who} קנה")), UiNode.Img("sp-tcard", g.Art(e[2])),
                                e[3] != "0" ? UiNode.T("sp-plus", "+" + e[3]) : null);
                            break;
                        case "reserve":
                            line.Add(UiNode.T("", L($"{who} reserved", $"{who} зарезервировал", $"{who} שמר")), UiNode.Img("sp-tcard", g.Art(e[2])));
                            break;
                        case "reservetop":
                            line.Add(UiNode.T("", L($"{who} reserved a card from the pile", $"{who} зарезервировал карту из колоды", $"{who} שמר קלף מהערימה")),
                                UiNode.Img("sp-tcard", CardBack(int.TryParse(e[2], out var t) ? t : 1)));
                            break;
                        case "return":
                            line.Add(UiNode.T("", L($"{who} gave back", $"{who} вернул", $"{who} החזיר")), UiNode.Img("sp-tgem", Tok(Array.IndexOf(COLOR, e[2]))));
                            break;
                        case "noble":
                            line.Add(UiNode.T("", L($"A noble visits {who}", $"Знать посещает: {who}", $"אציל מבקר אצל {who}")),
                                UiNode.Img("sp-tnoble", "splendor/nobles/" + a.GetValueOrDefault("nobleart:" + e[2], "")), UiNode.T("sp-plus", "+3"));
                            break;
                        case "pass":
                            line.Add(UiNode.T("", L($"{who} could do nothing: the turn passes", $"{who}: ходить нечем, ход пропущен", $"{who} לא יכול לעשות כלום: התור עובר")));
                            break;
                        default:
                            line.Add(UiNode.T("", L($"{Name(e[0])} has 15 points: the last round!", $"У {Name(e[0])} 15 очков: последний круг!", $"ל{Name(e[0])} יש 15 נקודות: סיבוב אחרון!")));
                            break;
                    }
                    toast.Add(line);
                }
                return toast;
            }

            // ---- the bank: a tap picks a gem; the picked ones stand up ----
            private UiNode Bank()
            {
                var bank = g.Ints("bank");
                bool play = Mine && g.Phase == "play";
                var picked = play ? g.Pending(me!) : new List<string>();
                var box = B("sp-bank");
                for (int c = 0; c < 6; c++)
                {
                    int n = c < 5 ? picked.Count(x => x == COLOR[c]) : 0;
                    var gem = play && c < 5 ? Btn("sp-gem c-" + COLOR[c] + (n > 0 ? " picked" : ""), "", nameof(PickGem), new() { { "color", COLOR[c] } }, bank[c] == 0) : B("sp-gem c-" + COLOR[c]);
                    gem.Text = null;
                    gem.Add(UiNode.Img("", Tok(c)), UiNode.T("sp-n", (bank[c] - n).ToString()), n > 0 ? UiNode.T("sp-picked", "+" + n) : null);
                    box.Add(gem);
                }
                return box;
            }

            // ---- the viewer's own: points, nobles, what they have, reserved cards ----
            private UiNode? Me()
            {
                if (me == null) return B("sp-me none");
                return B("sp-me" + (Mine ? " turn" : ""), null,
                    B("sp-me-head", null, UiNode.T("sp-me-n", Name(me)), UiNode.T("sp-pts big", g.Pts(me).ToString()),
                        UiNode.T("sp-me-l", L("points", "очков", "נקודות")),
                        g.ListAttr("nobs:" + me).Count > 0 ? UiNode.T("sp-more nob", "♛" + g.ListAttr("nobs:" + me).Count) : null),
                    B("sp-me-body", null, Wealth(me, ""), Reserved(me, true)));
            }

            // ---- what to do now; at the end, who won and everyone's scores ----
            private UiNode Act()
            {
                var box = B("sp-act");
                if (g.Over)
                {
                    bool won = me != null && g.ListAttr("winnerIds").Contains(me);
                    box.Add(UiNode.T("sp-result" + (won ? " win" : ""), g.ResultText(lang)));
                    var t = B("sp-tbl", null, B("sp-tr head", null, UiNode.T("sp-td n", ""), UiNode.T("sp-td", L("Points", "Очки", "נקודות")),
                        UiNode.T("sp-td", L("Cards", "Карты", "קלפים")), UiNode.T("sp-td", L("Nobles", "Знать", "אצילים"))));
                    foreach (var s in g.ListAttr("order").OrderByDescending(g.Pts).ThenBy(g.Cards))
                        t.Add(B("sp-tr" + (s == me ? " me" : ""), null, UiNode.T("sp-td n", Name(s)), UiNode.T("sp-td sum", g.Pts(s).ToString()),
                            UiNode.T("sp-td", g.Cards(s).ToString()), UiNode.T("sp-td", g.ListAttr("nobs:" + s).Count.ToString())));
                    box.Add(t);
                    box.Add(B("sp-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                box.Add(UiNode.T("sp-now" + (Mine ? " mine" : ""), Now()));
                var btns = B("sp-btns");
                if (Mine && g.Phase == "play" && g.Pending(me!).Count > 0)
                {
                    btns.Add(Btn("ui-btn primary", L("Take", "Взять", "קח"), nameof(TakeGems), null, !g.TakeReady(me!)));
                    btns.Add(Btn("ui-btn", L("Put back", "Вернуть", "החזר"), nameof(ClearPick)));
                }
                if (Mine && g.Phase == "play" && !g.CanDoAnything(me!))
                    btns.Add(Btn("ui-btn primary", L("Pass", "Пропустить ход", "דלג על התור"), nameof(PassTurn)));
                box.Add(btns);
                if (Mine && g.Phase == "discard") pops.Add(Discard());
                if (Mine && g.Phase == "noble") pops.Add(NobleChoice());
                return box;
            }

            private string Now()
            {
                string cur = g.GameData.CurrentTurnId ?? "";
                if (!Mine)
                    return g.Phase switch
                    {
                        "discard" => L($"{Name(cur)} is giving back gems.", $"{Name(cur)} возвращает камни.", $"{Name(cur)} מחזיר אבנים."),
                        "noble" => L($"{Name(cur)} is choosing a noble.", $"{Name(cur)} выбирает знать.", $"{Name(cur)} בוחר אציל."),
                        _ => L($"{Name(cur)}'s turn.", $"Ходит {Name(cur)}.", $"התור של {Name(cur)}."),
                    };
                if (g.Phase == "discard") return L("Over 10 gems: give some back.", "Больше 10 камней: верните лишние.", "יותר מ-10 אבנים: החזר כמה.");
                if (g.Phase == "noble") return L("Two nobles would come: choose one.", "Готовы прийти двое: выберите одного.", "שני אצילים יכולים לבוא: בחר אחד.");
                var p = g.Pending(me!);
                if (p.Count == 0) return L("Your turn: tap gems to take, or a card to buy or reserve.", "Ваш ход: нажмите на камни или на карту.", "תורך: הקש על אבנים כדי לקחת, או על קלף כדי לקנות או לשמור.");
                return g.TakeReady(me!) ? L("Take them - or tap a gem again to change.", "Возьмите их или измените выбор.", "קח אותן - או הקש שוב על אבן כדי לשנות.")
                                       : L("Three of different colours, or two of one (tap it again).", "Три разных цвета или два одного (нажмите ещё раз).", "שלוש בצבעים שונים, או שתיים מאותו צבע (הקש עליה שוב).");
            }

            // over 10: the player's gems, a tap gives one back
            private UiNode Discard()
            {
                var tok = g.Ints("tok:" + me!);
                int over = tok.Sum() - MAX_TOK;
                var gems = B("sp-bank give");
                for (int c = 0; c < 6; c++)
                {
                    if (tok[c] == 0) continue;
                    var b = Btn("sp-gem c-" + COLOR[c], "", nameof(ReturnGem), new() { { "color", COLOR[c] } });
                    b.Text = null;
                    gems.Add(b.Add(UiNode.Img("", Tok(c)), UiNode.T("sp-n", tok[c].ToString())));
                }
                return B("sp-force", null, B("ui-sheet", null,
                    UiNode.T("ui-h1", L($"Give back {over}", $"Верните {over}", $"החזר {over}")),
                    UiNode.T("ui-p", L("You may hold 10 gems at most. Tap the ones to give back.", "Можно держать не больше 10 камней. Нажмите на те, что вернёте.", "אפשר להחזיק עד 10 אבנים. הקש על אלה שתחזיר.")),
                    gems));
            }

            private UiNode NobleChoice()
            {
                var a = g.GameData.Attributes;
                var row = B("sp-nobles choose");
                foreach (var n in g.NoblesFor(me!))
                {
                    var b = Btn("sp-noblebtn", "", nameof(ChooseNoble), new() { { "noble", n } });
                    b.Text = null;
                    b.Url = "splendor/nobles/" + a.GetValueOrDefault("nobleart:" + n, "");
                    row.Add(b);
                }
                return B("sp-force", null, B("ui-sheet", null,
                    UiNode.T("ui-h1", L("Choose a noble", "Выберите знать", "בחר אציל")),
                    UiNode.T("ui-p", L("Your cards are enough for more than one. One comes now; another may come on a later turn.", "Ваших карт хватает на нескольких. Придёт один, другой может прийти позже.", "הקלפים שלך מספיקים ליותר מאחד. אחד בא עכשיו; אחר יכול לבוא בתור מאוחר יותר.")),
                    row));
            }
        }
    }
}
