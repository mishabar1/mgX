using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // =====================================================================================
    // REVERSI (Othello; ReversiRules): Black against White on 8x8, Black first, four discs in the middle to start. A disc is
    // placed where it flanks a line of the opponent's discs, and every line it flanks turns over. A player with no such
    // square passes; when neither can place, the one with more discs wins (equal: a draw). A 2D game made for a phone held
    // upright: the opponent at the top, the board, the player and what to do at the bottom. The squares where the player
    // may place show a dot; a tap places. The look is GameContent/games/reversi/ui.css.
    //
    // State, in GameData.Attributes: board (64 characters, square c + 8 r, c and r 0..7; b Black, w White, "." empty),
    // turn (black | white), last ("c,r": the disc placed last), lastSide (who placed it), flipped (the discs it turned,
    // "c,r;c,r;..."), pass (the side that had no move and passed, until the next disc), moves (discs placed), end (count |
    // resign), over, winnerColor, ev / evs (the last thing that happened: place|side|discs turned, or resign|side).
    // =====================================================================================
    public class ReversiGameFlow : BoardGameFlow
    {
        public override string? Css => "reversi/ui.css";
        public ReversiGameFlow(GameData gameData) : base(gameData) { gameData.GameType = GameTypeEnum.REVERSI; }

        protected override Task Create()
        {
            new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "black");
            new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "white");
            return Task.CompletedTask;
        }

        protected override Task Setup() => Task.CompletedTask;

        protected override Task StartGame()
        {
            foreach (var k in new[] { "last", "lastSide", "flipped", "pass", "end", "over", "winnerColor", "result", "score", "ev", "evs" }) Del(k);
            Set("board", Pack(ReversiRules.StartBoard())); Set("turn", "black"); Set("moves", "0");
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;

        public override string ResultText(string lang)
        {
            var b = Board();
            int nb = ReversiRules.Count(b, 'b'), nw = ReversiRules.Count(b, 'w');
            string w = Attr("winnerColor"), l = w == "black" ? "white" : "black";
            string Who(string side) { var p = getPlayerByAttribute("type", side); return p != null ? PlayerDisplayName(p) : side; }
            int hi = Math.Max(nb, nw), lo = Math.Min(nb, nw);
            return Attr("end") switch
            {
                "resign" => T(lang, $"{Who(l)} resigns: {Who(w)} wins!", $"{Who(l)} сдаётся: {Who(w)} побеждает!", $"{Who(l)} נכנע: {Who(w)} ניצח!"),
                _ when w == "" => T(lang, $"A draw, {nb}–{nw}.", $"Ничья, {nb}–{nw}.", $"תיקו, {nb}–{nw}."),
                _ => T(lang, $"{Who(w)} wins {hi}–{lo}!", $"{Who(w)} побеждает {hi}–{lo}!", $"{Who(w)} ניצח {hi}–{lo}!"),
            };
        }

        // ============================ state helpers ============================
        private string Attr(string k) => GameData.Attributes.GetValueOrDefault(k, "") ?? "";
        private void Set(string k, string v) => GameData.Attributes[k] = v;
        private void Del(string k) => GameData.Attributes.Remove(k);
        private int Num(string k) => int.TryParse(Attr(k), out var v) ? v : 0;
        private bool Over => GameData.Attributes.ContainsKey("over");
        private static char Side(string color) => color == "black" ? 'b' : 'w';
        private static string Opp(string color) => color == "black" ? "white" : "black";

        private char[,] Board()
        {
            var b = new char[8, 8];
            var s = Attr("board");
            for (int i = 0; i < 64; i++) if (s[i] != '.') b[i % 8, i / 8] = s[i];
            return b;
        }
        private static string Pack(char[,] b)
        {
            var s = new char[64];
            for (int i = 0; i < 64; i++) s[i] = b[i % 8, i / 8] == '\0' ? '.' : b[i % 8, i / 8];
            return new string(s);
        }

        // ============================ the moves ============================
        /// <summary>A disc placed (args at "c,r") where it turns at least one of the opponent's.</summary>
        [GameAction]
        public async Task Place(ExecuteActionData d)
        {
            var a = Arg(d, "at").Split(',');
            if (!Over && CallerToMove(d) && a.Length == 2 && int.TryParse(a[0], out var c) && int.TryParse(a[1], out var r)
                && ReversiRules.Flips(Board(), c, r, Side(Turn)).Count > 0)
                PlaceAt(c, r);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task Resign(ExecuteActionData d)
        {
            if (!Over && ControlsSeat(d, d.Player))
            {
                string s = d.Player!.GetStringAttribute("type");
                Set("over", "1"); Set("end", "resign"); Set("winnerColor", Opp(s));
                Ev("resign", s);
            }
            await Task.CompletedTask;
        }

        private static string Arg(ExecuteActionData d, string key) => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";

        private void Ev(params string[] parts)
        {
            Set("ev", (Num("ev") + 1).ToString());
            Set("evs", string.Join("|", parts));
        }

        /// <summary>The disc placed, the lines it flanks turned; the turn passes, or stays when the other side has no
        /// move (it passes); when neither can place, the count decides.</summary>
        private void PlaceAt(int c, int r)
        {
            SaveUndoPoint();
            string mover = Turn;
            char me = Side(mover);
            var b = Board();
            var flips = ReversiRules.Flips(b, c, r, me);
            b = ReversiRules.Apply(b, c, r, me);
            Set("board", Pack(b));
            Set("last", $"{c},{r}"); Set("lastSide", mover);
            Set("flipped", string.Join(";", flips.Select(f => $"{f.c},{f.r}")));
            Set("moves", (Num("moves") + 1).ToString());
            Ev("place", mover, flips.Count.ToString());
            Del("pass");
            if (ReversiRules.HasMove(b, Side(Opp(mover)))) Set("turn", Opp(mover));
            else if (ReversiRules.HasMove(b, me)) Set("pass", Opp(mover));
            else
            {
                int nb = ReversiRules.Count(b, 'b'), nw = ReversiRules.Count(b, 'w');
                Set("over", "1"); Set("end", "count");
                if (nb == nw) Del("winnerColor"); else Set("winnerColor", nb > nw ? "black" : "white");
            }
        }

        protected override Task<bool> IsEndGame() => Task.FromResult(Over);

        // ============================ the bot ============================
        // A 3-ply search on the squares' worth and the moves left (ReversiRules.ChooseMove); the disc count at the end.
        public override bool IsAITurn(PlayerData player) => !Over && player.GetStringAttribute("type") == Turn;

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            var m = ReversiRules.ChooseMove(Board(), Side(player.GetStringAttribute("type")), 3, rnd);
            if (m == null) return false;
            PlaceAt(m.Value.c, m.Value.r);
            await Task.CompletedTask;
            return true;
        }

        // =====================================================================================
        // THE SCREEN: the opponent's bar, the board, the player's bar, what to do, the buttons.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly ReversiGameFlow g;
            private readonly List<UiNode> pops = new();
            /// <summary>The viewer's side, or Black for a watcher.</summary>
            private readonly string side;

            public Ui(ReversiGameFlow flow, string? userId, string lang)
                : base(flow, userId, lang, flow.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList())
            {
                g = flow;
                side = me != null ? flow.GameData.Players.First(p => p.Id == me).GetStringAttribute("type") : "black";
            }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Reversi", "Реверси", "רברסי"),
                "begin" => L("Start the game", "Начать игру", "התחל משחק"),
                _ => key,
            };

            private bool Mine => me != null && !g.Over && g.Turn == side;
            private string SideName(string color) => color == "black" ? L("Black", "Чёрные", "שחור") : L("White", "Белые", "לבן");
            private PlayerData? SeatOf(string color) => g.getPlayerByAttribute("type", color);

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui rv", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                var frame = B("ui-frame rv-frame", null, Top(), Bar(Opp(side)), BoardBox(), Bar(side), Bottom(), Voice());
                frame.Add(B("rv-pops", null, pops.ToArray()));
                return new List<UiNode> { B("ui rv", null, frame) };
            }

            protected override UiNode Top(bool score = true) => B("ui-top rv-top", null, Back(), Tv());

            // ---- a player's bar: who, their colour, how many discs they have, whose move it is ----
            private UiNode Bar(string color)
            {
                var seat = SeatOf(color);
                bool turn = !g.Over && g.Turn == color;
                return B("rv-bar" + (turn ? " turn" : "") + (color == side ? " me" : ""), null,
                    B("rv-disc sm " + (color == "black" ? "b" : "w")),
                    UiNode.T("rv-name", seat != null ? BaseGameFlow.PlayerDisplayName(seat) : SideName(color)),
                    turn && seat?.Type == PlayerTypeEnum.AI ? UiNode.T("rv-think", L("thinking…", "думает…", "חושב…")) : null,
                    B("ui-grow"),
                    UiNode.T("rv-count", ReversiRules.Count(g.Board(), Side(color)).ToString()));
            }

            // ---- the board: the discs, the one placed last marked, a dot where the player may place ----
            private UiNode BoardBox()
            {
                var b = g.Board();
                var flipped = g.Attr("flipped").Split(';', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                string last = g.Attr("last");
                var legal = Mine ? ReversiRules.LegalMoves(b, Side(side)).ToHashSet() : new();
                var grid = B("rv-grid");
                for (int r = 0; r < 8; r++)
                    for (int c = 0; c < 8; c++)
                    {
                        var sq = B("rv-sq");
                        if (b[c, r] != '\0')
                            sq.Add(B("rv-disc " + (b[c, r] == 'b' ? "b" : "w") + ($"{c},{r}" == last ? " last" : "") + (flipped.Contains($"{c},{r}") ? " flipped" : "")));
                        else if (legal.Contains((c, r)))
                        {
                            var t = Btn("rv-to", "", nameof(Place), new() { { "at", $"{c},{r}" } });
                            t.Text = null;
                            sq.Add(t);
                        }
                        grid.Add(sq);
                    }
                return B("rv-boardbox", null, B("rv-board", null, grid));
            }

            // ---- the bottom ----
            private UiNode Bottom()
            {
                var box = B("rv-act");
                if (g.Over)
                {
                    bool won = me != null && g.Attr("winnerColor") == side;
                    box.Add(UiNode.T("rv-result" + (won ? " win" : ""), g.ResultText(lang)));
                    box.Add(B("rv-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                box.Add(UiNode.T("rv-now" + (Mine ? " mine" : ""), Now()));
                if (me == null) return box;
                var btns = B("rv-btns");
                // Undo: one's own last disc (against a bot: with its reply)
                var opp = SeatOf(Opp(side));
                bool lastMine = g.Attr("lastSide") == side;
                bool undo = opp?.Type == PlayerTypeEnum.AI ? g.Num("moves") >= (side == "black" ? 1 : 2) && (Mine || lastMine) : lastMine;
                if (undo) btns.Add(Btn("ui-btn", L("Undo", "Отменить", "בטל"), "@undo"));
                btns.Add(Btn("ui-btn", L("Resign", "Сдаться", "היכנע"), null).Toggles("resign"));
                box.Add(btns);
                pops.Add(B("ui-pop rv-sheet", null, B("ui-sheet", null, Close("resign"),
                    UiNode.T("ui-h1", L("Resign the game?", "Сдаться?", "להיכנע?")),
                    B("rv-btns", null, Btn("ui-btn primary", L("Resign", "Сдаться", "היכנע"), nameof(Resign))))).SetId("resign"));
                return box;
            }

            private string Now()
            {
                var ev = g.Attr("evs").Split('|');
                string last = ev.Length == 3 && ev[0] == "place"
                    ? L($"{SideName(ev[1])} turned {ev[2]}. ", $"{SideName(ev[1])}: перевёрнуто {ev[2]}. ", $"{SideName(ev[1])} הפך {ev[2]}. ") : "";
                string pass = g.Attr("pass");
                if (pass != "") last += L($"{SideName(pass)} has no move and passes. ", $"{SideName(pass)}: хода нет, пропуск. ", $"ל{SideName(pass)} אין מהלך - מדלג. ");
                if (Mine) return last + L("Your move: tap a dot to place a disc.", "Ваш ход: нажмите на точку, чтобы поставить фишку.", "תורך: הקישו על נקודה כדי להניח דיסקית.");
                var seat = SeatOf(g.Turn);
                string who = seat != null ? BaseGameFlow.PlayerDisplayName(seat) : SideName(g.Turn);
                return last + L($"{SideName(g.Turn)} ({who}) to move.", $"Ход {(g.Turn == "black" ? "чёрных" : "белых")} ({who}).", $"תור {SideName(g.Turn)} ({who}).");
            }
        }
    }
}
