using System;
using System.Collections.Generic;
using System.Linq;
using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // Durak (Дурак) — 2..10 players, a 2D game: the server builds each viewer's screen (Screen2D),
    // the look is GameContent/games/durak/ui.css. State lives entirely in GameData.Attributes.
    //
    // Two kinds, chosen in the waiting room (opt:mode): "throw" (подкидной, the default) and
    // "transfer" (переводной). Up to six players play with one 36-card deck, seven to ten with two.
    //
    // A bout: the attacker opens with a card; the defender (the next player still holding cards)
    // beats the open card (higher of its suit, or a trump), or Takes. In "transfer" a defender who
    // has beaten nothing yet may instead play a card of the same rank: the attack passes on to the
    // next player (who must hold enough cards to answer it), and the one who passed it on becomes
    // the attacker. Once every card on the table is beaten - or the defender has said Take - every
    // other player still holding cards may throw in a card of a rank on the table, never more
    // cards in a bout than the defender held when it began (and six at most). Each says Pass when
    // done (a player with nothing to throw in has passed already); when all have, the bout ends:
    // the beaten cards go off the table (бито) and the defender attacks next, or the defender
    // takes them all and the player after them attacks. Then everyone draws up to six, the
    // attacker first and the defender last. When the deck is empty, a player with no cards is out;
    // the last one holding cards is the Durak.
    //
    // Attributes: hand:<seat>, deck (the deck's order, bottom first), stock, trump, trumpCard,
    // field ("att>def,att,..."), discard (how many cards are off the table), attacker, defender,
    // taking ("1" once the defender said Take), passed (seats that passed this round), defStart
    // (the defender's hand when the bout began), out:<seat>, ev ("seq|kind|seat|n|other": the last
    // thing that happened, for the toast and the cards flying off: take, bito, transfer) and
    // evCards, over / durak / winnerIds at the end, opt:mode, cardBack.
    public class DurakGameFlow : BaseGameFlow
    {
        private const int SEATS = 10;

        public override int MinPlayers => 2;
        public override string? Css => "durak/ui.css";

        // ===================== SECRECY =====================
        // Each viewer gets their own copy (DataRepository.ViewFor): another seat's hand and the deck's
        // order are taken out of the attributes, and the screen shows a viewer only their own cards.
        public override bool HasHiddenInfo => true;

        public override void RedactFor(GameData view, string? userId)
        {
            if (view.GameStatus == GameStatusEnum.ENDED || view.Attributes?.ContainsKey("over") == true) return;   // the end is public
            RedactOtherSeatKeys(view, new[] { "hand:" }, SeatIdsOf(view, userId));
            RedactAllKeys(view, new[] { "deck" });
        }

        public DurakGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.DURAK;
        }

        // ============================ lifecycle ============================
        protected override Task Create()
        {
            for (int i = 0; i < SEATS; i++)
                new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "p" + (i + 1));
            return Task.CompletedTask;
        }

        protected override Task Setup() => Task.CompletedTask;

        // The waiting room's options: the kind of game, and the colour of the card backs.
        public override bool SetOption(string? userId, string name, string value)
        {
            if (name == "mode") GameData.Attributes["opt:mode"] = value == "transfer" ? "transfer" : "throw";
            else if (name == "back") GameData.Attributes["cardBack"] = value;
            else return false;
            return true;
        }

        private bool Transfer => GameData.Attributes.GetValueOrDefault("opt:mode") == "transfer";

        protected override Task StartGame()
        {
            var seats = Occupied();
            var rnd = new Random();
            var deck = DurakRules.BuildDeck(DurakRules.DecksFor(seats.Count));
            DurakRules.Shuffle(deck, rnd);

            var trump = deck[0];                    // the bottom card is the trump
            GameData.Attributes["trump"] = trump.Suit.ToString();
            GameData.Attributes["trumpCard"] = trump.Code;

            foreach (var k in GameData.Attributes.Keys.Where(k => k.StartsWith("out:") || k.StartsWith("hand:")).ToList())
                GameData.Attributes.Remove(k);
            for (int i = 0; i < DurakRules.HandSize; i++)
                foreach (var id in seats)
                {
                    var h = GetHand(id);
                    h.Add(DrawTop(deck));
                    SetHand(id, h);
                }
            SetDeck(deck);

            SetField(new());
            GameData.Attributes["discard"] = "0";
            foreach (var k in new[] { "over", "durak", "winnerIds", "taking", "passed", "ev", "evCards" }) GameData.Attributes.Remove(k);

            // The lowest trump opens; nobody holds one: the first player.
            char t = trump.Suit;
            string first = seats.Select(id => (id, low: GetHand(id).Where(c => c.Suit == t).Select(c => c.Rank).DefaultIfEmpty(99).Min()))
                                .OrderBy(x => x.low).First().id;
            if (GetHand(first).All(c => c.Suit != t)) first = seats[0];
            GameData.Attributes["attacker"] = first;
            GameData.Attributes["defender"] = NextInPlay(first);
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
            var d = GameData.Attributes.GetValueOrDefault("durak", "");
            return d == "" ? T(lang, "Draw!", "Ничья!", "תיקו!")
                           : T(lang, $"{Name(d)} is the Durak!", $"{Name(d)} — дурак!", $"{Name(d)} הוא הדוראק!");
        }

        // ============================ player actions ============================
        private static string CodeOf(ExecuteActionData d)
            => d?.args != null && d.args.TryGetValue("code", out var v) ? v : "";

        [GameAction] public async Task AttackCard(ExecuteActionData d) { DoAttack(d.Player!.Id, CodeOf(d)); await Task.CompletedTask; }
        [GameAction] public async Task DefendCard(ExecuteActionData d) { DoDefend(d.Player!.Id, CodeOf(d)); await Task.CompletedTask; }
        [GameAction] public async Task TransferCard(ExecuteActionData d) { DoTransfer(d.Player!.Id, CodeOf(d)); await Task.CompletedTask; }
        [GameAction] public async Task TakeCards(ExecuteActionData d) { DoTake(d.Player!.Id); await Task.CompletedTask; }
        [GameAction] public async Task Pass(ExecuteActionData d) { DoPass(d.Player!.Id); await Task.CompletedTask; }

        // ============================ whose move ============================
        private bool Over => GameData.Attributes.ContainsKey("over");
        private bool Taking => GameData.Attributes.GetValueOrDefault("taking") == "1";
        /// <summary>The defender has an open card to beat (and has not said Take).</summary>
        private bool DefenderToAct => !Over && !Taking && GetField().Any(p => p.def == null);
        /// <summary>Everything on the table is beaten, or the defender takes: the others may throw in.</summary>
        private bool ThrowInTime => !Over && GetField().Count > 0 && (Taking || GetField().All(p => p.def != null));
        private HashSet<string> Passed => GameData.Attributes.GetValueOrDefault("passed", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        private int Limit => Math.Min(6, int.TryParse(GameData.Attributes.GetValueOrDefault("defStart"), out var n) ? n : 6);

        /// <summary>A player who still has to throw in or pass.</summary>
        private bool Waiting(string id) => ThrowInTime && id != Defender && InPlay(id) && !Passed.Contains(id) && LegalAttacks(id).Count > 0;

        // A bot moves when it has to; the same rule marks a person's turn (act:<seat>, the turn alerts).
        public override bool IsAITurn(PlayerData player)
        {
            if (Over) return false;
            if (GetField().Count == 0) return player.Id == Attacker;
            if (DefenderToAct) return player.Id == Defender;
            return Waiting(player.Id);
        }

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            await Task.CompletedTask;
            if (!IsAITurn(player)) return false;
            char trump = Trump;
            string id = player.Id;
            var hand = GetHand(id).OrderBy(c => Val(c, trump)).ToList();
            if (GetField().Count == 0) DoAttack(id, hand[0].Code);
            else if (DefenderToAct)
            {
                var pass = LegalTransfers(id).Select(DurakRules.Parse).Where(c => c.Suit != trump).OrderBy(c => c.Rank).Select(c => c.Code).FirstOrDefault();
                var beat = LegalDefends(id).Select(DurakRules.Parse).OrderBy(c => Val(c, trump)).Select(c => c.Code).FirstOrDefault();
                if (pass != null) DoTransfer(id, pass);
                else if (beat != null) DoDefend(id, beat);
                else DoTake(id);
            }
            else
            {
                // throw in the cheapest plain card that fits; keep trumps
                var add = LegalAttacks(id).Select(DurakRules.Parse).Where(c => c.Suit != trump).OrderBy(c => c.Rank).Select(c => c.Code).FirstOrDefault();
                if (add != null) DoAttack(id, add); else DoPass(id);
            }
            return true;
        }

        // ============================ rules ============================
        private void DoAttack(string actorId, string code)
        {
            if (!LegalAttacks(actorId).Contains(code)) return;
            var field = GetField();
            var hand = GetHand(actorId);
            if (field.Count == 0)   // a new bout
            {
                GameData.Attributes["defStart"] = GetHand(Defender).Count.ToString();
                GameData.Attributes.Remove("passed");
            }
            hand.RemoveAll(c => c.Code == code);
            field.Add((DurakRules.Parse(code), null));
            SetHand(actorId, hand);
            SetField(field);
            Advance();
        }

        private void DoDefend(string actorId, string code)
        {
            if (actorId != Defender || !LegalDefends(actorId).Contains(code)) return;
            var field = GetField();
            int idx = field.FindIndex(p => p.def == null);
            var hand = GetHand(actorId);
            hand.RemoveAll(c => c.Code == code);
            field[idx] = (field[idx].att, DurakRules.Parse(code));
            SetHand(actorId, hand);
            SetField(field);
            GameData.Attributes.Remove("passed");   // a new rank on the table: everyone may throw in again
            Advance();
        }

        private void DoTransfer(string actorId, string code)
        {
            if (actorId != Defender || !LegalTransfers(actorId).Contains(code)) return;
            var field = GetField();
            var hand = GetHand(actorId);
            hand.RemoveAll(c => c.Code == code);
            field.Add((DurakRules.Parse(code), null));
            SetHand(actorId, hand);
            SetField(field);
            string next = NextInPlay(actorId);
            GameData.Attributes["attacker"] = actorId;
            GameData.Attributes["defender"] = next;
            GameData.Attributes["defStart"] = GetHand(next).Count.ToString();
            GameData.Attributes.Remove("passed");
            Event("transfer", actorId, field.Count, next, new());
        }

        private void DoTake(string actorId)
        {
            if (actorId != Defender || !DefenderToAct) return;
            GameData.Attributes["taking"] = "1";
            GameData.Attributes.Remove("passed");
            Advance();
        }

        private void DoPass(string actorId)
        {
            if (!ThrowInTime || actorId == Defender || !InPlay(actorId)) return;
            var p = Passed;
            p.Add(actorId);
            GameData.Attributes["passed"] = string.Join(",", p);
            Advance();
        }

        /// <summary>When nobody has anything left to throw in, the bout ends.</summary>
        private void Advance()
        {
            if (!ThrowInTime || Occupied().Any(Waiting)) return;
            var field = GetField();
            var cards = field.SelectMany(p => p.def == null ? new[] { p.att } : new[] { p.att, p.def.Value }).ToList();
            string att = Attacker, def = Defender;
            SetField(new());
            GameData.Attributes.Remove("passed");
            GameData.Attributes.Remove("defStart");
            if (Taking)
            {
                GameData.Attributes.Remove("taking");
                var hand = GetHand(def);
                hand.AddRange(cards);
                SetHand(def, hand);
                Event("take", def, cards.Count, "", cards);
                Refill(att, def);
                string na = NextInPlay(def);   // the one who took is skipped
                GameData.Attributes["attacker"] = na;
                GameData.Attributes["defender"] = NextInPlay(na);
            }
            else
            {
                GameData.Attributes["discard"] = (int.Parse(GameData.Attributes.GetValueOrDefault("discard", "0")) + cards.Count).ToString();
                Event("bito", def, cards.Count, "", cards);
                Refill(att, def);
                string na = InPlay(def) ? def : NextInPlay(def);   // the defender attacks next
                GameData.Attributes["attacker"] = na;
                GameData.Attributes["defender"] = NextInPlay(na);
            }
            EndCheck();
        }

        // Up to six, in turn: the attacker first, everyone else round the table, the defender last.
        private void Refill(string firstAttacker, string defender)
        {
            var occ = Occupied();
            int start = Math.Max(0, occ.IndexOf(firstAttacker));
            var order = Enumerable.Range(0, occ.Count).Select(k => occ[(start + k) % occ.Count]).Where(id => id != defender).Append(defender);
            var deck = GetDeck();
            foreach (var id in order)
            {
                var hand = GetHand(id);
                while (hand.Count < DurakRules.HandSize && deck.Count > 0) hand.Add(DrawTop(deck));
                SetHand(id, hand);
            }
            SetDeck(deck);
        }

        private void EndCheck()
        {
            if (GetDeck().Count > 0) return;
            var occ = Occupied();
            foreach (var id in occ)
                if (GetHand(id).Count == 0) GameData.Attributes["out:" + id] = "1";   // no cards and none to draw: safe
            var withCards = occ.Where(id => GetHand(id).Count > 0).ToList();
            if (withCards.Count > 1) return;
            GameData.Attributes["over"] = "1";
            if (withCards.Count == 1) GameData.Attributes["durak"] = withCards[0];
            GameData.Attributes["winnerIds"] = string.Join(",", occ.Where(id => !withCards.Contains(id)));
        }

        private void Event(string kind, string seat, int n, string other, List<DurakRules.Card> cards)
        {
            int seq = int.TryParse(GameData.Attributes.GetValueOrDefault("ev", "0").Split('|')[0], out var s) ? s + 1 : 1;
            GameData.Attributes["ev"] = $"{seq}|{kind}|{seat}|{n}|{other}";
            GameData.Attributes["evCards"] = string.Join(",", cards.Select(c => c.Code));
        }

        // ---- what a seat may play ----
        /// <summary>To open a bout (the attacker), or to throw in: a card of a rank on the table, within the limit.</summary>
        private HashSet<string> LegalAttacks(string id)
        {
            var hand = GetHand(id);
            var field = GetField();
            if (Over || !InPlay(id) || id == Defender) return new();
            if (field.Count == 0) return id == Attacker ? hand.Select(c => c.Code).ToHashSet() : new();
            if (!ThrowInTime || field.Count >= Limit) return new();
            var ranks = field.SelectMany(p => p.def == null ? new[] { p.att.Rank } : new[] { p.att.Rank, p.def.Value.Rank }).ToHashSet();
            return hand.Where(c => ranks.Contains(c.Rank)).Select(c => c.Code).ToHashSet();
        }

        private HashSet<string> LegalDefends(string id)
        {
            if (id != Defender || !DefenderToAct) return new();
            var open = GetField().First(p => p.def == null).att;
            return GetHand(id).Where(c => DurakRules.Beats(c, open, Trump)).Select(c => c.Code).ToHashSet();
        }

        /// <summary>Transfer: nothing beaten yet, a card of the same rank, and the next player holds enough to answer.</summary>
        private HashSet<string> LegalTransfers(string id)
        {
            var field = GetField();
            if (!Transfer || id != Defender || !DefenderToAct || field.Any(p => p.def != null)) return new();
            string next = NextInPlay(id);
            if (next == "" || field.Count + 1 > 6 || GetHand(next).Count < field.Count + 1) return new();
            int rank = field[0].att.Rank;
            return GetHand(id).Where(c => c.Rank == rank).Select(c => c.Code).ToHashSet();
        }

        // ============================ helpers ============================
        private string Attacker => GameData.Attributes.GetValueOrDefault("attacker", "");
        private string Defender => GameData.Attributes.GetValueOrDefault("defender", "");
        private char Trump => GameData.Attributes.TryGetValue("trump", out var t) && t.Length > 0 ? t[0] : 'S';

        /// <summary>Occupied seats (HUMAN or AI), in order round the table.</summary>
        private List<string> Occupied()
            => GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList();

        /// <summary>A seat still in the game: occupied and holding cards.</summary>
        private bool InPlay(string id) => Occupied().Contains(id) && GetHand(id).Count > 0;

        /// <summary>The next seat after this one, round the table, that still holds cards.</summary>
        private string NextInPlay(string afterId)
        {
            var occ = Occupied();
            int start = Math.Max(0, occ.IndexOf(afterId));
            for (int k = 1; k <= occ.Count; k++)
            {
                var cand = occ[(start + k) % occ.Count];
                if (cand != afterId && InPlay(cand)) return cand;
            }
            return "";
        }

        private string Name(string seatId)
        {
            var p = GameData.Players.Find(x => x.Id == seatId);
            return p != null ? PlayerDisplayName(p) : "?";
        }

        private static int Val(DurakRules.Card c, char trump) => c.Rank + (c.Suit == trump ? 100 : 0);

        private static List<DurakRules.Card> Cards(string s)
            => string.IsNullOrEmpty(s) ? new() : s.Split(',').Select(DurakRules.Parse).ToList();

        private List<DurakRules.Card> GetHand(string seatId) => Cards(GameData.Attributes.GetValueOrDefault("hand:" + seatId, ""));
        private void SetHand(string seatId, List<DurakRules.Card> cards)
            => GameData.Attributes["hand:" + seatId] = string.Join(",", cards.Select(c => c.Code));

        private List<DurakRules.Card> GetDeck() => Cards(GameData.Attributes.GetValueOrDefault("deck", ""));
        private void SetDeck(List<DurakRules.Card> deck)
        {
            GameData.Attributes["deck"] = string.Join(",", deck.Select(c => c.Code));
            GameData.Attributes["stock"] = deck.Count.ToString();
        }

        private static DurakRules.Card DrawTop(List<DurakRules.Card> deck)
        {
            var c = deck[^1]; deck.RemoveAt(deck.Count - 1); return c;
        }

        private List<(DurakRules.Card att, DurakRules.Card? def)> GetField()
        {
            var s = GameData.Attributes.GetValueOrDefault("field", "");
            var list = new List<(DurakRules.Card, DurakRules.Card?)>();
            if (string.IsNullOrEmpty(s)) return list;
            foreach (var e in s.Split(','))
            {
                var parts = e.Split('>');
                list.Add((DurakRules.Parse(parts[0]), parts.Length > 1 ? DurakRules.Parse(parts[1]) : null));
            }
            return list;
        }
        private void SetField(List<(DurakRules.Card att, DurakRules.Card? def)> field)
            => GameData.Attributes["field"] = string.Join(",", field.Select(p => p.def == null ? p.att.Code : $"{p.att.Code}>{p.def.Value.Code}"));

        private string BackUrl() => GameData.Attributes.GetValueOrDefault("cardBack", "red") switch
        {
            "blue" => "common/back/blue-57.webp",
            "green" => "common/back/green-15.webp",
            "brown" => "common/back/brown-14.webp",
            _ => "common/back/red-56.webp",
        };

        // =====================================================================================
        // THE SCREEN. One viewer's whole screen, in their language, made for a phone held upright:
        // the others across the top, the table in the middle, the viewer's own cards at the bottom.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly DurakGameFlow g;

            public Ui(DurakGameFlow flow, string? userId, string lang) : base(flow, userId, lang, flow.Occupied()) { g = flow; }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Durak", "Дурак", "דוראק"),
                "begin"      => L("Deal the cards", "Раздать карты", "חלק קלפים"),
                _ => key,
            };

            private string ModeName(bool transfer) => transfer ? L("Transfer", "Переводной", "עם העברה") : L("Throw-in", "Подкидной", "עם הוספה");

            // The waiting room: the kind of game and the card backs (the host chooses), and the decks this table will use.
            protected override UiNode? LobbyOptions()
            {
                UiNode? Opt(string name, string value, string text, bool on)
                    => host ? Btn("ui-opt" + (on ? " on" : ""), text, "@option", new() { { "name", name }, { "value", value } })
                            : on ? UiNode.T("ui-opt on fixed", text) : null;
                int players = g.Occupied().Count;
                string back = g.GameData.Attributes.GetValueOrDefault("cardBack", "red");
                var backs = B("ui-opts", null, new[] { "red", "blue", "green", "brown" }.Select(c =>
                {
                    var b = host ? Btn("dk-back" + (c == back ? " on" : ""), "", "@option", new() { { "name", "back" }, { "value", c } }) : B("dk-back" + (c == back ? " on" : ""));
                    b.Text = null;
                    return (UiNode?)(host || c == back ? b.Add(UiNode.Img("", BackFile(c))) : null);
                }).ToArray());
                return B("ui-optbox", null,
                    Label(L("Kind of game", "Вид игры", "סוג המשחק")),
                    B("ui-opts", null, Opt("mode", "throw", ModeName(false), !g.Transfer), Opt("mode", "transfer", ModeName(true), g.Transfer)),
                    UiNode.T("ui-p", g.Transfer
                        ? L("The defender may pass the attack on with a card of the same rank.", "Отбивающийся может перевести ход картой того же достоинства.", "המתגונן יכול להעביר את ההתקפה הלאה בקלף מאותה דרגה.")
                        : L("The others throw in cards of the ranks on the table.", "Остальные подкидывают карты того же достоинства, что на столе.", "האחרים מוסיפים קלפים מהדרגות שעל השולחן.")),
                    Label(L("Card backs", "Рубашка карт", "גב הקלפים")), backs,
                    UiNode.T("ui-p", DurakRules.DecksFor(Math.Max(players, 1)) == 2
                        ? L("7–10 players: two decks of 36.", "7–10 игроков: две колоды по 36.", "7–10 שחקנים: שתי חפיסות של 36.")
                        : L("Up to 6 players: one deck of 36; 7–10: two.", "До 6 игроков: одна колода из 36, 7–10: две.", "עד 6 שחקנים: חפיסה אחת של 36; 7–10: שתיים.")));
            }

            private static string BackFile(string c) => c switch
            {
                "blue" => "common/back/blue-57.webp",
                "green" => "common/back/green-15.webp",
                "brown" => "common/back/brown-14.webp",
                _ => "common/back/red-56.webp",
            };

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui dk", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                return new List<UiNode> { B("ui dk", null, Game()) };
            }

            // The top line: the way back, the trump, the deck, what is off the table, the kind of game.
            protected override UiNode Top(bool score = true)
            {
                var top = B("ui-top dk-top", null, Back(), Tv());
                if (!score) return top;
                var a = g.GameData.Attributes;
                char trump = g.Trump;
                string left = a.GetValueOrDefault("stock", "0");
                return top.Add(B("dk-info", null,
                    B("dk-deck", null,
                        left != "0" ? UiNode.Img("dk-trumpcard", DurakRules.FrontUrl(DurakRules.Parse(a.GetValueOrDefault("trumpCard", "6S")))) : null,
                        left != "0" ? UiNode.Img("dk-pile", g.BackUrl()) : null,
                        UiNode.T("dk-n", left)),
                    B("dk-trump s" + trump, null, UiNode.T("dk-suit", Suit(trump)), UiNode.T("dk-lbl", L("trump", "козырь", "שליט"))),
                    B("dk-off", null, UiNode.T("dk-n", a.GetValueOrDefault("discard", "0")), UiNode.T("dk-lbl", L("off", "бито", "ביטו"))),
                    UiNode.T("dk-mode", ModeName(g.Transfer))));
            }

            private static string Suit(char s) => s switch { 'C' => "♣", 'D' => "♦", 'H' => "♥", _ => "♠" };

            private UiNode Game()
            {
                var frame = B("ui-frame dk-frame", null, Top());
                frame.Add(Others());
                frame.Add(Table());
                frame.Add(Act());
                frame.Add(Hand());
                frame.Add(Voice());
                return frame;
            }

            // ---- the others, in order round the table from the viewer's left ----
            private UiNode Others()
            {
                int k = me != null ? occ.IndexOf(me) : -1;
                var ids = Enumerable.Range(1, n - (me != null ? 1 : 0)).Select(i => occ[(k + i + n) % n]).ToList();
                var box = B("dk-opps n" + ids.Count);
                foreach (var id in ids) box.Add(Opp(id));
                return box;
            }

            private UiNode Opp(string id)
            {
                var a = g.GameData.Attributes;
                int cards = g.GetHand(id).Count;
                bool att = id == g.Attacker && !g.Over, def = id == g.Defender && !g.Over;
                bool outNow = a.ContainsKey("out:" + id);
                bool durak = g.Over && a.GetValueOrDefault("durak") == id;
                bool acts = !g.Over && g.IsAITurn(g.GameData.Players.First(p => p.Id == id));
                string? bubble = null;
                if (!g.Over && def && g.Taking) bubble = L("I take", "Беру", "לוקח");
                else if (!g.Over && g.ThrowInTime && g.Passed.Contains(id)) bubble = id == g.Attacker && !g.Taking ? L("Done", "Бито", "ביטו") : L("Pass", "Пас", "פאס");

                var av = Av(id, false, att ? B("ui-b dk-role att", "⚔") : def ? B("ui-b dk-role def", "🛡") : null);
                var chip = B("dk-opp" + (att ? " att" : "") + (def ? " def" : "") + (acts ? " acts" : "") + (outNow ? " out" : "") + (durak ? " durak" : ""), null,
                    av,
                    UiNode.T("dk-opp-n", Name(id)),
                    outNow ? UiNode.T("dk-count safe", "✓")
                           : B("dk-count", null, UiNode.Img("", g.BackUrl()), UiNode.T("", cards.ToString())),
                    bubble == null ? null : UiNode.T("dk-bubble", bubble));
                return chip;
            }

            // ---- the table: the pairs, what just happened ----
            private UiNode Table()
            {
                var field = g.GetField();
                var table = B("dk-table n" + field.Count);
                var pairs = B("dk-pairs");
                for (int i = 0; i < field.Count; i++)
                {
                    var (att, def) = field[i];
                    pairs.Add(B("dk-pair" + (def == null ? " open" : ""), null,
                        UiNode.Img("dk-card", DurakRules.FrontUrl(att)),
                        def == null ? null : UiNode.Img("dk-card dk-def", DurakRules.FrontUrl(def.Value))));
                }
                table.Add(pairs);
                // the same nodes on every update, in the same places: the client keeps an element by its place, so an
                // animation plays when its node is new or its class changes - not because something before it came or went
                table.Add(UiNode.T("dk-empty", field.Count == 0 && !g.Over
                    ? L($"{Name(g.Attacker)} attacks {Name(g.Defender)}", $"{Name(g.Attacker)} ходит под {Name(g.Defender)}", $"{Name(g.Attacker)} תוקף את {Name(g.Defender)}") : ""));

                // the last thing that happened: a line over the table, and the cards flying to whoever took them, or off the table
                var ev = g.GameData.Attributes.GetValueOrDefault("ev", "").Split('|');
                if (ev.Length != 5) return table.Add(UiNode.T("dk-toast", ""), B("dk-fly"));
                {
                    string parity = int.Parse(ev[0]) % 2 == 0 ? " a" : " b";   // a new event changes the class, and so plays its animation again
                    string who = ev[2] == me ? L("You", "Вы", "אתה") : Name(ev[2]);
                    string text = ev[1] switch
                    {
                        "take" => ev[2] == me ? L($"You take {Count(ev[3])}", $"Вы берёте карты: {ev[3]}", $"אתה לוקח {CountHe(ev[3])}")
                                              : L($"{who} takes {Count(ev[3])}", $"{who} берёт карты: {ev[3]}", $"{who} לוקח {CountHe(ev[3])}"),
                        "bito" => L("Beaten! Off the table", "Бито!", "ביטו! הקלפים יוצאים"),
                        _ => ev[4] == me ? L($"{who} transfers the attack to you!", $"{who} переводит на вас!", $"{who} מעביר אליך את ההתקפה!")
                                         : L($"{who} transfers to {Name(ev[4])}", $"{who} переводит на {Name(ev[4])}", $"{who} מעביר ל{Name(ev[4])}"),
                    };
                    table.Add(UiNode.T("dk-toast " + ev[1] + parity, text));
                    var flying = Cards(g.GameData.Attributes.GetValueOrDefault("evCards", ""));
                    string to = ev[1] == "bito" ? "off" : ev[2] == me ? "me" : "them";
                    var fly = B("dk-fly to-" + to + parity);
                    foreach (var c in flying.Take(12)) fly.Add(UiNode.Img("dk-card", DurakRules.FrontUrl(c)));
                    table.Add(fly);
                }
                return table;
            }

            private static string Count(string n) => n == "1" ? "1 card" : n + " cards";
            private static string CountHe(string n) => n == "1" ? "קלף אחד" : n + " קלפים";

            // ---- what the viewer does now: the line, and the buttons ----
            private UiNode Act()
            {
                var box = B("dk-act");
                if (g.Over)
                {
                    var d = g.GameData.Attributes.GetValueOrDefault("durak", "");
                    bool lost = d != "" && d == me;
                    box.Add(UiNode.T("dk-result " + (lost ? "lose" : "win"),
                        d == "" ? L("Draw!", "Ничья!", "תיקו!") : lost ? L("You are the Durak!", "Вы — дурак!", "אתה הדוראק!") : g.ResultText(lang)));
                    box.Add(B("dk-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                bool mine = me != null && g.IsAITurn(g.GameData.Players.First(p => p.Id == me));
                box.Add(UiNode.T("dk-now" + (mine ? " mine" : ""), Now()));
                if (me == null) return box;
                var btns = B("dk-btns");
                if (g.DefenderToAct && me == g.Defender)
                    btns.Add(Btn("ui-btn dk-take", L("Take", "Беру", "לוקח"), nameof(TakeCards)));
                if (g.Waiting(me))
                    btns.Add(Btn("ui-btn primary", me == g.Attacker && !g.Taking ? L("Done", "Бито", "ביטו") : L("Pass", "Пас", "פאס"), nameof(Pass)));
                return box.Add(btns);
            }

            private string Now()
            {
                string att = Name(g.Attacker), def = Name(g.Defender);
                if (me != null && !g.InPlay(me) && g.GetDeck().Count == 0) return L("You are out of cards: safe!", "У вас нет карт — вы вышли!", "נגמרו לך הקלפים: יצאת!");
                if (g.GetField().Count == 0)
                    return me == g.Attacker ? L("Your move: tap a card to attack.", "Ваш ход: нажмите на карту.", "תורך: הקש על קלף כדי לתקוף.")
                         : me == g.Defender ? L($"{att} attacks you.", $"{att} ходит под вас.", $"{att} תוקף אותך.")
                         : L($"{att} attacks {def}.", $"{att} ходит под {def}.", $"{att} תוקף את {def}.");
                if (g.DefenderToAct)
                {
                    if (me != g.Defender) return L($"{def} is defending.", $"{def} отбивается.", $"{def} מתגונן.");
                    bool canBeat = g.LegalDefends(me).Count > 0, canPass = g.LegalTransfers(me).Count > 0;
                    return canBeat && canPass ? L("Beat the open card, pass it on with a card of its rank, or Take.", "Побейте открытую карту, переведите картой того же достоинства или берите.", "הכה את הקלף הפתוח, העבר בקלף מאותה דרגה, או קח.")
                         : canBeat ? L("Beat the open card, or Take.", "Побейте открытую карту или берите.", "הכה את הקלף הפתוח, או קח.")
                         : canPass ? L("You cannot beat it: pass it on with a card of its rank, or Take.", "Нечем побить: переведите или берите.", "אין במה להכות: העבר או קח.")
                         : L("You cannot beat it: Take.", "Нечем побить: берите.", "אין במה להכות: קח.");
                }
                if (me != null && g.Waiting(me))
                    return g.Taking ? L($"{def} takes: throw in more, or Pass.", $"{def} берёт: подкиньте ещё или Пас.", $"{def} לוקח: הוסף עוד, או פאס.")
                                    : L("Throw in a card of a rank on the table, or " + (me == g.Attacker ? "Done." : "Pass."),
                                        "Подкиньте карту того же достоинства или " + (me == g.Attacker ? "Бито." : "Пас."),
                                        "הוסף קלף מדרגה שעל השולחן, או " + (me == g.Attacker ? "ביטו." : "פאס."));
                return g.Taking ? L($"{def} takes. The others may throw in.", $"{def} берёт. Остальные могут подкинуть.", $"{def} לוקח. האחרים יכולים להוסיף.")
                                : L("Everything is beaten. The others may throw in.", "Всё побито. Остальные могут подкинуть.", "הכול הוכה. האחרים יכולים להוסיף.");
            }

            // ---- the viewer's own cards: tap one to play it ----
            private UiNode Hand()
            {
                var hand = B("dk-hand");
                var box = B("dk-handbox", null, hand);
                if (me == null) return box;
                char trump = g.Trump;
                var cards = g.GetHand(me).OrderBy(c => c.Suit == trump ? 1 : 0).ThenBy(c => c.Suit).ThenBy(c => c.Rank).ThenBy(c => c.Copy).ToList();
                var attack = g.LegalAttacks(me);
                var beat = g.LegalDefends(me);
                var pass = g.LegalTransfers(me);
                hand.Var("n", Math.Max(1, cards.Count).ToString());
                var pops = new List<UiNode>();
                foreach (var c in cards)
                {
                    string code = c.Code;
                    bool b = beat.Contains(code), p = pass.Contains(code), a = attack.Contains(code);
                    bool play = a || b || p;
                    var args = new Dictionary<string, string> { { "code", code } };
                    UiNode card;
                    if (b && p)
                    {
                        // both: ask which
                        string id = "pick-" + code;
                        card = Btn("dk-card play", "", null).Toggles(id);
                        pops.Add(B("ui-pop dk-pick", null, B("ui-sheet", null, Close(id),
                            UiNode.Img("dk-card big", DurakRules.FrontUrl(c)),
                            Btn("ui-btn primary", L("Beat", "Побить", "להכות"), nameof(DefendCard), args),
                            Btn("ui-btn", L("Pass it on", "Перевести", "להעביר"), nameof(TransferCard), args))).SetId(id));
                    }
                    else card = Btn("dk-card" + (play ? " play" : "") + (c.Suit == trump ? " trump" : ""), "",
                                    a ? nameof(AttackCard) : b ? nameof(DefendCard) : p ? nameof(TransferCard) : null, play ? args : null, !play);
                    card.Text = null;
                    card.Url = DurakRules.FrontUrl(c);
                    hand.Add(card);
                }
                return box.Add(pops.ToArray());
            }
        }
    }
}
