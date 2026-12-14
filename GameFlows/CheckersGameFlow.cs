using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // =====================================================================================
    // CHECKERS (American rules, 8x8; CheckersRules): Black against Red, Black first; men move one square forward
    // diagonally, kings both ways; a capture is a must; a jump goes on while the same piece can jump again; a man that
    // reaches the far row becomes a king, and that ends the move. A 2D game made for a phone held upright: the opponent at
    // the top, the board (the player's own side at the bottom, a dark square in each player's left corner), the player
    // and what to do at the bottom.
    // A tap on one's own piece shows where it may go (a ring on each piece of the opponent it jumps); a tap on one of them
    // moves. A jump that can go on keeps the turn: the same piece shows its next jumps at once. The end: the side to move
    // has no piece or no move (the other wins); a draw by the same position three times, forty moves each without a
    // capture or a man moving, or agreement; a resignation. The look is GameContent/games/checkers/ui.css.
    //
    // State, in GameData.Attributes: board (64 characters, square c + 8 r, c and r 0..7; b Black men on rows 0..2 to start,
    // moving to higher rows; w Red men on rows 5..7, moving to lower rows; B / W kings; "." empty; play is on squares with
    // c + r odd), turn (black | red), jump ("c,r": the piece in the middle of a jump that goes on), path (the squares the
    // last move went through, "c,r;c,r;..."), stepcap / stepman (the move in progress: pieces taken so far, a man moving),
    // moves (moves made), quiet (moves in a row without a capture or a man moving), hist (the positions so far, for
    // repetition), drawOffer (the side that offers a draw), end (taken | blocked | repetition | forty | agreed | resign),
    // over, winnerColor, ev / evs (the last thing that happened: kind|side|pieces taken|1 when a king was made).
    // =====================================================================================
    public class CheckersGameFlow : BoardGameFlow
    {
        public override string? Css => "checkers/ui.css";
        public CheckersGameFlow(GameData gameData) : base(gameData) { gameData.GameType = GameTypeEnum.CHECKERS; }

        protected override Task Create()
        {
            new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "black");
            new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "red");
            return Task.CompletedTask;
        }

        protected override Task Setup() => Task.CompletedTask;

        protected override Task StartGame()
        {
            foreach (var k in new[] { "jump", "path", "stepcap", "stepman", "drawOffer", "end", "over", "winnerColor", "result", "ev", "evs" }) Del(k);
            Set("board", Pack(CheckersRules.StartBoard())); Set("turn", "black"); Set("moves", "0"); Set("quiet", "0");
            Set("hist", Key());
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;

        public override string ResultText(string lang)
        {
            string w = Attr("winnerColor"), l = w == "black" ? "red" : "black";
            string Who(string side) { var p = getPlayerByAttribute("type", side); return p != null ? PlayerDisplayName(p) : side; }
            return Attr("end") switch
            {
                "taken" => T(lang, $"{Who(l)} has no pieces left: {Who(w)} wins!", $"У {Who(l)} не осталось шашек: {Who(w)} побеждает!", $"{Who(l)}: לא נשארו כלים. {Who(w)} ניצח!"),
                "blocked" => T(lang, $"{Who(l)} cannot move: {Who(w)} wins!", $"{Who(l)} некуда ходить: {Who(w)} побеждает!", $"{Who(l)}: אין מהלך. {Who(w)} ניצח!"),
                "resign" => T(lang, $"{Who(l)} resigns: {Who(w)} wins!", $"{Who(l)} сдаётся: {Who(w)} побеждает!", $"{Who(l)} נכנע: {Who(w)} ניצח!"),
                "repetition" => T(lang, "The same position three times: a draw.", "Троекратное повторение: ничья.", "אותה עמדה שלוש פעמים: תיקו."),
                "forty" => T(lang, "Forty moves each without a capture or a man moving: a draw.", "Сорок ходов каждого без взятий и ходов простыми: ничья.", "ארבעים מסעים לכל צד בלי הכאה ובלי מסע של אבן: תיקו."),
                "agreed" => T(lang, "A draw, agreed.", "Ничья по согласию.", "תיקו בהסכמה."),
                _ => "",
            };
        }

        // ============================ state helpers ============================
        private string Attr(string k) => GameData.Attributes.GetValueOrDefault(k, "") ?? "";
        private void Set(string k, string v) => GameData.Attributes[k] = v;
        private void Del(string k) => GameData.Attributes.Remove(k);
        private int Num(string k) => int.TryParse(Attr(k), out var v) ? v : 0;
        private bool Over => GameData.Attributes.ContainsKey("over");
        private static char Side(string color) => color == "black" ? 'b' : 'w';
        private static string Opp(string color) => color == "black" ? "red" : "black";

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
        /// <summary>A position, for repetition: the pieces and the side to move.</summary>
        private string Key() => Attr("board") + Attr("turn")[0];

        /// <summary>A side's material: a man 100, a king 150.</summary>
        private static int Material(char[,] b, char side)
        {
            int v = 0;
            for (int c = 0; c < 8; c++) for (int r = 0; r < 8; r++) if (CheckersRules.Color(b[c, r]) == side) v += char.IsUpper(b[c, r]) ? 150 : 100;
            return v;
        }

        /// <summary>Where the piece on (c,r) may go now, one step at a time: a plain move, or one jump with the square of the
        /// piece it takes. Only the side to move; in a jump that goes on, only the jumping piece.</summary>
        private List<(int c, int r, (int c, int r)? cap)> Steps(int c, int r)
        {
            var res = new List<(int c, int r, (int c, int r)? cap)>();
            var b = Board();
            string jump = Attr("jump");
            if (Over || CheckersRules.Color(b[c, r]) != Side(Turn) || jump != "" && jump != $"{c},{r}") return res;
            foreach (var m in CheckersRules.LegalMoves(b, Side(Turn)))
            {
                if (m.FromC != c || m.FromR != r) continue;
                (int c, int r, (int c, int r)? cap) s = m.IsCapture ? (2 * m.Captured[0].c - c, 2 * m.Captured[0].r - r, m.Captured[0]) : (m.ToC, m.ToR, null);
                if (!res.Any(x => x.c == s.c && x.r == s.r)) res.Add(s);
            }
            return res;
        }

        // ============================ the moves ============================
        /// <summary>A step (args from "c,r", to "c,r"): a plain move or one jump.</summary>
        [GameAction]
        public async Task Move(ExecuteActionData d)
        {
            var f = Arg(d, "from").Split(','); var t = Arg(d, "to").Split(',');
            if (!Over && CallerToMove(d) && f.Length == 2 && t.Length == 2
                && int.TryParse(f[0], out var fc) && int.TryParse(f[1], out var fr) && int.TryParse(t[0], out var tc) && int.TryParse(t[1], out var tr)
                && fc is >= 0 and < 8 && fr is >= 0 and < 8)
            {
                var steps = Steps(fc, fr);
                int i = steps.FindIndex(x => x.c == tc && x.r == tr);
                if (i >= 0) Step(fc, fr, tc, tr, steps[i].cap);
            }
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task Resign(ExecuteActionData d)
        {
            if (!Over && ControlsSeat(d, d.Player)) { string s = d.Player!.GetStringAttribute("type"); End("resign", Opp(s)); Ev("resign", s); }
            await Task.CompletedTask;
        }

        /// <summary>A draw offered to the other side; a bot answers at once (yes when it is not ahead in material).</summary>
        [GameAction]
        public async Task OfferDraw(ExecuteActionData d)
        {
            if (!Over && ControlsSeat(d, d.Player) && Attr("drawOffer") == "")
            {
                string side = d.Player!.GetStringAttribute("type");
                var other = getPlayerByAttribute("type", Opp(side));
                if (other?.Type == PlayerTypeEnum.AI)
                {
                    var b = Board();
                    if (Material(b, Side(Opp(side))) <= Material(b, Side(side))) End("agreed", "");
                    else Ev("nodraw", Opp(side));
                }
                else { Set("drawOffer", side); Ev("offer", side); }
            }
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task AnswerDraw(ExecuteActionData d)
        {
            string offer = Attr("drawOffer");
            if (!Over && offer != "" && ControlsSeat(d, d.Player) && d.Player!.GetStringAttribute("type") == Opp(offer))
            {
                Del("drawOffer");
                if (Arg(d, "yes") == "1") End("agreed", ""); else Ev("nodraw", Opp(offer));
            }
            await Task.CompletedTask;
        }

        private static string Arg(ExecuteActionData d, string key) => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";

        private void Ev(params string[] parts)
        {
            Set("ev", (Num("ev") + 1).ToString());
            Set("evs", string.Join("|", parts));
        }

        private void End(string how, string winner)
        {
            Set("over", "1"); Set("end", how);
            if (winner == "") Del("winnerColor"); else Set("winnerColor", winner);
            Del("drawOffer"); Del("jump");
        }

        /// <summary>One step of a move: the piece goes, a piece jumped is taken, a man on the far row is crowned. A jump that
        /// can go on (and no crowning) keeps the turn; otherwise the move is made: the turn passes and the end is checked.</summary>
        private void Step(int fc, int fr, int tc, int tr, (int c, int r)? cap)
        {
            SaveUndoPoint();
            var b = Board();
            char p = b[fc, fr], me = CheckersRules.Color(p);
            if (Attr("jump") == "") { Set("path", $"{fc},{fr}"); Set("stepcap", "0"); Set("stepman", char.IsLower(p) ? "1" : "0"); }
            b[fc, fr] = '\0';
            if (cap is { } x) { b[x.c, x.r] = '\0'; Set("stepcap", (Num("stepcap") + 1).ToString()); }
            bool crown = char.IsLower(p) && (me == 'b' ? tr == 7 : tr == 0);
            b[tc, tr] = crown ? char.ToUpper(p) : p;
            Set("board", Pack(b));
            Set("path", Attr("path") + $";{tc},{tr}");
            Del("drawOffer");
            if (cap != null && !crown && CheckersRules.LegalMoves(b, me).Any(m => m.FromC == tc && m.FromR == tr && m.IsCapture))
            {
                Set("jump", $"{tc},{tr}");
                return;
            }
            Del("jump");
            string mover = Turn;
            int took = Num("stepcap");
            Set("moves", (Num("moves") + 1).ToString());
            Set("quiet", took > 0 || Attr("stepman") == "1" ? "0" : (Num("quiet") + 1).ToString());
            Set("turn", Opp(mover));
            var hist = Attr("hist").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
            string key = Key();
            hist.Add(key);
            Set("hist", string.Join(";", hist.TakeLast(120)));
            Ev(took > 0 ? "take" : "move", mover, took.ToString(), crown ? "1" : "0");
            char next = Side(Turn);
            if (!CheckersRules.HasAnyLegal(b, next)) End(CheckersRules.Count(b, next) == 0 ? "taken" : "blocked", mover);
            else if (hist.Count(h => h == key) >= 3) End("repetition", "");
            else if (Num("quiet") >= 80) End("forty", "");
        }

        protected override Task<bool> IsEndGame() => Task.FromResult(Over);

        // ============================ the bot ============================
        // A 6-ply search (CheckersRules.ChooseMove); its whole move is played step by step, as a player's would be.
        public override bool IsAITurn(PlayerData player) => !Over && player.GetStringAttribute("type") == Turn;

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            var m = CheckersRules.ChooseMove(Board(), Side(player.GetStringAttribute("type")), 6, rnd);
            if (m == null) return false;
            if (!m.IsCapture) Step(m.FromC, m.FromR, m.ToC, m.ToR, null);
            else
            {
                int c = m.FromC, r = m.FromR;
                foreach (var x in m.Captured) { int nc = 2 * x.c - c, nr = 2 * x.r - r; Step(c, r, nc, nr, x); c = nc; r = nr; }
            }
            await Task.CompletedTask;
            return true;
        }

        // =====================================================================================
        // THE SCREEN: the opponent's bar, the board seen from the player's side, the player's bar, what to do, the buttons.
        // A tap on one's own piece opens where it may go ("pick/<c,r>": one piece at a time, in the client); a move closes
        // them. In a jump that goes on, the jumping piece's next jumps are open without a tap.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly CheckersGameFlow g;
            private readonly List<UiNode> pops = new();
            /// <summary>The viewer's side, or Black for a watcher (the board's bottom).</summary>
            private readonly string side;

            public Ui(CheckersGameFlow flow, string? userId, string lang)
                : base(flow, userId, lang, flow.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList())
            {
                g = flow;
                side = me != null ? flow.GameData.Players.First(p => p.Id == me).GetStringAttribute("type") : "black";
            }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Checkers", "Шашки", "דמקה"),
                "begin" => L("Start the game", "Начать игру", "התחל משחק"),
                _ => key,
            };

            private bool Mine => me != null && !g.Over && g.Turn == side;
            private string SideName(string color) => color == "black" ? L("Black", "Чёрные", "שחור") : L("Red", "Красные", "אדום");
            private PlayerData? SeatOf(string color) => g.getPlayerByAttribute("type", color);
            /// <summary>A piece: a disc of its colour, a crown on a king.</summary>
            private UiNode Man(char p, string cls = "")
            {
                var n = B(("ck-man " + (CheckersRules.Color(p) == 'b' ? "b" : "r") + " " + cls).Trim());
                if (char.IsUpper(p)) n.Add(UiNode.T("ck-crown", "♛︎"));
                return n;
            }

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui ck", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                var frame = B("ui-frame ck-frame", null, Top(), Bar(Opp(side)), BoardBox(), Bar(side), Bottom(), Voice());
                frame.Add(B("ck-pops", null, pops.ToArray()));
                return new List<UiNode> { B("ui ck", null, frame) };
            }

            protected override UiNode Top(bool score = true) => B("ui-top ck-top", null, Back(), Tv());

            // ---- a player's bar: who, their colour, their pieces left (kings among them), whose move it is ----
            private UiNode Bar(string color)
            {
                var seat = SeatOf(color);
                var b = g.Board();
                char s = Side(color);
                int men = 0, kings = 0;
                for (int c = 0; c < 8; c++) for (int r = 0; r < 8; r++) if (CheckersRules.Color(b[c, r]) == s) { if (char.IsUpper(b[c, r])) kings++; else men++; }
                bool turn = !g.Over && g.Turn == color;
                return B("ck-bar" + (turn ? " turn" : "") + (color == side ? " me" : ""), null,
                    Man(s, "sm"),
                    UiNode.T("ck-name", seat != null ? BaseGameFlow.PlayerDisplayName(seat) : SideName(color)),
                    turn && seat?.Type == PlayerTypeEnum.AI ? UiNode.T("ck-think", L("thinking…", "думает…", "חושב…")) : null,
                    B("ui-grow"),
                    B("ck-left", null, Man(s, "sm"), UiNode.T("ck-n", men.ToString())),
                    kings > 0 ? B("ck-left", null, Man(char.ToUpper(s), "sm"), UiNode.T("ck-n", kings.ToString())) : null);
            }

            // ---- the board: Black sees row 0 at the bottom, Red row 7; each has a dark square in the left corner ----
            private UiNode BoardBox()
            {
                var b = g.Board();
                bool black = side == "black";
                var path = g.Attr("path").Split(';', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
                bool jumping = g.Attr("jump") != "";
                bool must = Mine && CheckersRules.LegalMoves(b, Side(side)).Any(m => m.IsCapture);
                var board = B("ck-board");
                var grid = B("ck-grid");
                var layer = B("ck-moves-layer");
                for (int row = 0; row < 8; row++)
                    for (int col = 0; col < 8; col++)
                    {
                        int c = black ? 7 - col : col, r = black ? 7 - row : row;
                        var sq = B("ck-sq " + ((c + r) % 2 == 1 ? "dark" : "light") + (path.Contains($"{c},{r}") ? " last" : ""));
                        char p = b[c, r];
                        if (p != '\0')
                        {
                            var steps = Mine ? g.Steps(c, r) : new();
                            if (steps.Count > 0 && jumping)
                            {
                                sq.Add(Man(p, "jumping"));
                                layer.Add(StepsOf(null, c, r, col, row, steps, black));
                            }
                            else if (steps.Count > 0)
                            {
                                string id = $"pick/{c},{r}";
                                var btn = Btn("ck-pick" + (must ? " must" : ""), "", null).Toggles(id);
                                btn.Text = null;
                                sq.Add(btn.Add(Man(p)));
                                layer.Add(StepsOf(id, c, r, col, row, steps, black));
                            }
                            else sq.Add(Man(p));
                        }
                        grid.Add(sq);
                    }
                board.Add(grid, layer);
                return B("ck-boardbox", null, board);
            }

            private static string Cell(int i) => Pct(i * 12.5 + 6.25);

            /// <summary>A piece's steps: its square marked, a dot where it may go, and on a jump a ring on the piece it takes.
            /// Open on a tap (id), or at once in a jump that goes on (no id).</summary>
            private UiNode StepsOf(string? id, int c, int r, int col, int row, List<(int c, int r, (int c, int r)? cap)> steps, bool black)
            {
                var box = B("ck-moves" + (id == null ? " on" : ""));
                if (id != null) box.SetId(id);
                box.Add(B("ck-from").Var("x", Cell(col)).Var("y", Cell(row)));
                foreach (var s in steps)
                {
                    if (s.cap is { } x) box.Add(B("ck-hit").Var("x", Cell(black ? 7 - x.c : x.c)).Var("y", Cell(black ? 7 - x.r : x.r)));
                    var t = Btn("ck-to" + (s.cap != null ? " take" : ""), "", nameof(Move), new() { { "from", $"{c},{r}" }, { "to", $"{s.c},{s.r}" } });
                    t.Text = null;
                    box.Add(t.Var("x", Cell(black ? 7 - s.c : s.c)).Var("y", Cell(black ? 7 - s.r : s.r)));
                }
                return box;
            }

            // ---- the bottom ----
            private UiNode Bottom()
            {
                var box = B("ck-act");
                if (g.Over)
                {
                    bool won = me != null && g.Attr("winnerColor") == side;
                    box.Add(UiNode.T("ck-result" + (won ? " win" : ""), g.ResultText(lang)));
                    box.Add(B("ck-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                box.Add(UiNode.T("ck-now" + (Mine ? " mine" : ""), Now()));
                if (me == null) return box;
                var btns = B("ck-btns");
                // Undo: one's own last move or jump (against a bot: with its reply)
                var opp = SeatOf(Opp(side));
                bool lastMine = g.Num("moves") > 0 && g.Turn == Opp(side);
                bool midJump = Mine && g.Attr("jump") != "";
                bool undo = midJump || (opp?.Type == PlayerTypeEnum.AI ? g.Num("moves") >= (side == "black" ? 1 : 2) && (Mine || lastMine) : lastMine);
                if (undo) btns.Add(Btn("ui-btn", L("Undo", "Отменить", "בטל"), "@undo"));
                if (g.Attr("drawOffer") == "") btns.Add(Btn("ui-btn", L("Offer a draw", "Предложить ничью", "הצע תיקו"), nameof(OfferDraw)));
                btns.Add(Btn("ui-btn", L("Resign", "Сдаться", "היכנע"), null).Toggles("resign"));
                box.Add(btns);
                pops.Add(B("ui-pop ck-sheet", null, B("ui-sheet", null, Close("resign"),
                    UiNode.T("ui-h1", L("Resign the game?", "Сдаться?", "להיכנע?")),
                    B("ck-btns", null, Btn("ui-btn primary", L("Resign", "Сдаться", "היכנע"), nameof(Resign))))).SetId("resign"));
                if (g.Attr("drawOffer") == Opp(side))
                    pops.Add(B("ck-force", null, B("ui-sheet", null,
                        UiNode.T("ui-h1", L($"{Name(opp!.Id)} offers a draw", $"{Name(opp!.Id)} предлагает ничью", $"{Name(opp!.Id)} מציע תיקו")),
                        B("ck-btns", null,
                            Btn("ui-btn primary", L("Accept", "Согласиться", "קבל"), nameof(AnswerDraw), new() { { "yes", "1" } }),
                            Btn("ui-btn", L("Play on", "Играть дальше", "המשך לשחק"), nameof(AnswerDraw), new() { { "yes", "0" } })))));
                return box;
            }

            private string Now()
            {
                var ev = g.Attr("evs").Split('|');
                string last = "";
                if (ev.Length == 4 && ev[0] == "take")
                    last = L($"{SideName(ev[1])} took {ev[2]}. ", $"{SideName(ev[1])}: взято {ev[2]}. ", $"{SideName(ev[1])} לקח {ev[2]}. ");
                if (ev.Length == 4 && ev[3] == "1") last += L($"{SideName(ev[1])}: a new king! ", $"{SideName(ev[1])}: новая дамка! ", $"{SideName(ev[1])}: מלך חדש! ");
                if (ev.Length >= 2 && ev[0] == "nodraw" && ev[1] != side && me != null)
                    last = L("The draw is declined. ", "От ничьей отказались. ", "התיקו נדחה. ") + last;
                if (g.Attr("drawOffer") == side) return L("Your draw offer waits for an answer.", "Ваше предложение ничьей ждёт ответа.", "הצעת התיקו שלך ממתינה לתשובה.");
                if (Mine && g.Attr("jump") != "") return L("Jump again: tap where it goes on.", "Бейте дальше: нажмите, куда она идёт.", "קפצו שוב: הקישו לאן הכלי ממשיך.");
                if (Mine && CheckersRules.LegalMoves(g.Board(), Side(side)).Any(m => m.IsCapture))
                    return last + L("You must take: tap a ringed piece, then where it jumps.", "Нужно бить: нажмите на выделенную шашку, затем куда она прыгает.", "חובה להכות: הקישו על כלי מסומן, ואז לאן הוא קופץ.");
                if (Mine) return last + L("Your move: tap a piece, then where it goes.", "Ваш ход: нажмите на шашку, затем куда она идёт.", "תורך: הקישו על כלי, ואז לאן הוא הולך.");
                var seat = SeatOf(g.Turn);
                string who = seat != null ? BaseGameFlow.PlayerDisplayName(seat) : SideName(g.Turn);
                return last + L($"{SideName(g.Turn)} ({who}) to move.", $"Ход {(g.Turn == "black" ? "чёрных" : "красных")} ({who}).", $"תור {SideName(g.Turn)} ({who}).");
            }
        }
    }
}
