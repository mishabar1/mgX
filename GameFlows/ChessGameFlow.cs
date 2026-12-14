using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // =====================================================================================
    // CHESS - the full rules (ChessRules: blocking, captures, castling, en passant, promotion to the piece the player
    // chooses, no move that leaves one's own king in check), a 2D game made for a phone held upright: the opponent at the
    // top, the board (the player's own side at the bottom), the player and what to do at the bottom.
    // A tap on one's own piece shows its moves (dots; a ring round a piece it takes) - only the moves that are legal; a tap
    // on one of them moves (a pawn reaching the last rank asks what it becomes). The end: checkmate; a draw by stalemate,
    // threefold repetition, fifty moves without a capture or a pawn move, a position where nobody can mate, or agreement;
    // a resignation. The look is GameContent/games/chess/ui.css.
    //
    // State, in GameData.Attributes: board (64 characters, square c + 8 r, file a..h = c 0..7, rank 1..8 = r 0..7; KQRBNP
    // White, kqrbnp Black, "." empty), turn (white | black), cast (the castlings still possible: some of "KQkq"), ep (the
    // square a pawn may be taken en passant on: "c,r"), half (moves since a capture or a pawn move), hist (the positions so
    // far, for repetition), last ("fc,fr,tc,tr"), moves (moves made), san (the last move written as in a score sheet),
    // drawOffer (the side that offers a draw), end (how it ended: mate | stalemate | repetition | fifty | dead | agreed |
    // resign), over, winnerColor.
    // =====================================================================================
    public class ChessGameFlow : BoardGameFlow
    {
        public override string? Css => "chess/ui.css";
        public ChessGameFlow(GameData gameData) : base(gameData) { gameData.GameType = GameTypeEnum.CHESS; }

        private const string START = "RNBQKBNR" + "PPPPPPPP" + "................................" + "pppppppp" + "rnbqkbnr";

        protected override Task Create()
        {
            new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "white");
            new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "black");
            return Task.CompletedTask;
        }

        protected override Task Setup() => Task.CompletedTask;

        protected override Task StartGame()
        {
            foreach (var k in new[] { "ep", "last", "san", "drawOffer", "end", "over", "winnerColor", "result", "ev", "evs" }) Del(k);
            Set("board", START); Set("turn", "white"); Set("cast", "KQkq"); Set("half", "0"); Set("moves", "0");
            Set("hist", Key());
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;

        public override string ResultText(string lang)
        {
            string w = Attr("winnerColor"), l = w == "white" ? "black" : "white";
            string Who(string side) { var p = getPlayerByAttribute("type", side); return p != null ? PlayerDisplayName(p) : side; }
            return Attr("end") switch
            {
                "mate" => T(lang, $"Checkmate: {Who(w)} wins!", $"Мат: {Who(w)} побеждает!", $"מט: {Who(w)} ניצח!"),
                "resign" => T(lang, $"{Who(l)} resigns: {Who(w)} wins!", $"{Who(l)} сдаётся: {Who(w)} побеждает!", $"{Who(l)} נכנע: {Who(w)} ניצח!"),
                "stalemate" => T(lang, "Stalemate: a draw.", "Пат: ничья.", "פט: תיקו."),
                "repetition" => T(lang, "The same position three times: a draw.", "Троекратное повторение: ничья.", "אותה עמדה שלוש פעמים: תיקו."),
                "fifty" => T(lang, "Fifty moves without a capture or a pawn move: a draw.", "Пятьдесят ходов без взятий и ходов пешкой: ничья.", "חמישים מסעים בלי הכאה ובלי מסע רגלי: תיקו."),
                "dead" => T(lang, "Nobody can mate any more: a draw.", "Мат поставить невозможно: ничья.", "אף אחד כבר לא יכול לתת מט: תיקו."),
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
        private static char Side(string color) => color == "white" ? 'w' : 'b';
        private static string Color(char side) => side == 'w' ? "white" : "black";
        private static string Opp(string color) => color == "white" ? "black" : "white";

        private ChessRules.Piece?[,] Board()
        {
            var b = new ChessRules.Piece?[8, 8];
            var s = Attr("board");
            for (int i = 0; i < 64; i++)
                if (s[i] != '.') b[i % 8, i / 8] = new ChessRules.Piece(char.IsUpper(s[i]) ? 'w' : 'b', char.ToUpper(s[i]));
            return b;
        }
        private static string Pack(ChessRules.Piece?[,] b)
        {
            var s = new char[64];
            for (int i = 0; i < 64; i++)
            {
                var p = b[i % 8, i / 8];
                s[i] = p == null ? '.' : p.Value.Color == 'w' ? p.Value.Type : char.ToLower(p.Value.Type);
            }
            return new string(s);
        }
        private (int c, int r)? Ep()
        {
            var p = Attr("ep").Split(',');
            return p.Length == 2 ? (int.Parse(p[0]), int.Parse(p[1])) : null;
        }
        private ChessRules.Castling Cast()
        {
            var c = Attr("cast");
            return new ChessRules.Castling { WhiteK = c.Contains('K'), WhiteQ = c.Contains('Q'), BlackK = c.Contains('k'), BlackQ = c.Contains('q') };
        }
        /// <summary>A position, for repetition: the pieces, the side to move, the castlings and en passant.</summary>
        private string Key() => Attr("board") + Attr("turn")[0] + Attr("cast") + Attr("ep");
        private List<ChessRules.Move> Moves(int c, int r) => ChessRules.LegalMoves(Board(), c, r, Ep(), Cast());

        // ============================ the moves ============================
        /// <summary>A move (args from "c,r", to "c,r"; promo Q | R | B | N for a pawn on the last rank).</summary>
        [GameAction]
        public async Task Move(ExecuteActionData d)
        {
            var f = Arg(d, "from").Split(','); var t = Arg(d, "to").Split(',');
            if (!Over && CallerToMove(d) && f.Length == 2 && t.Length == 2
                && int.TryParse(f[0], out var fc) && int.TryParse(f[1], out var fr) && int.TryParse(t[0], out var tc) && int.TryParse(t[1], out var tr)
                && fc is >= 0 and < 8 && fr is >= 0 and < 8 && Board()[fc, fr]?.Color == Side(Turn))
            {
                var m = Moves(fc, fr).Find(x => x.ToC == tc && x.ToR == tr);
                string promo = Arg(d, "promo");
                if (m != null)
                {
                    if (m.Promote) m.PromoteTo = promo is "R" or "B" or "N" ? promo[0] : 'Q';
                    ApplyMove(fc, fr, m);
                }
            }
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task Resign(ExecuteActionData d)
        {
            if (!Over && ControlsSeat(d, d.Player)) { End("resign", Opp(d.Player!.GetStringAttribute("type"))); Ev("resign", d.Player!.GetStringAttribute("type")); }
            await Task.CompletedTask;
        }

        /// <summary>A draw offered to the other side; a bot answers at once (yes when it is not ahead).</summary>
        [GameAction]
        public async Task OfferDraw(ExecuteActionData d)
        {
            if (!Over && ControlsSeat(d, d.Player) && Attr("drawOffer") == "")
            {
                string side = d.Player!.GetStringAttribute("type");
                var other = getPlayerByAttribute("type", Opp(side));
                if (other?.Type == PlayerTypeEnum.AI)
                {
                    if (ChessRules.Evaluate(Board(), Side(Opp(side))) <= 0) End("agreed", "");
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

        private void Ev(string kind, string side, string x = "")
        {
            Set("ev", (Num("ev") + 1).ToString());
            Set("evs", string.Join("|", kind, side, x));
        }

        private void End(string how, string winner)
        {
            Set("over", "1"); Set("end", how);
            if (winner == "") Del("winnerColor"); else Set("winnerColor", winner);
            Del("drawOffer");
        }

        /// <summary>A legal move made: the board, castling and en passant, the clocks of the draws, the turn, the end.</summary>
        private void ApplyMove(int fc, int fr, ChessRules.Move m)
        {
            SaveUndoPoint();
            var b = Board();
            var piece = b[fc, fr]!.Value;
            bool capture = b[m.ToC, m.ToR] != null || m.EnPassant;
            string san = San(b, fc, fr, m);
            var nb = ChessRules.Make(b, fc, fr, m);
            Set("board", Pack(nb));

            // castling rights: a king or rook that moves, a rook taken on its corner
            var cast = Attr("cast");
            if (piece.Type == 'K') cast = cast.Replace(piece.Color == 'w' ? "K" : "k", "").Replace(piece.Color == 'w' ? "Q" : "q", "");
            foreach (var (c, r) in new[] { (fc, fr), (m.ToC, m.ToR) })
            {
                if ((c, r) == (0, 0)) cast = cast.Replace("Q", "");
                if ((c, r) == (7, 0)) cast = cast.Replace("K", "");
                if ((c, r) == (0, 7)) cast = cast.Replace("q", "");
                if ((c, r) == (7, 7)) cast = cast.Replace("k", "");
            }
            Set("cast", cast);
            if (m.DoublePush) Set("ep", $"{m.ToC},{(fr + m.ToR) / 2}"); else Del("ep");
            Set("half", capture || piece.Type == 'P' ? "0" : (Num("half") + 1).ToString());
            Set("turn", Opp(Turn));
            Set("last", $"{fc},{fr},{m.ToC},{m.ToR}");
            Set("moves", (Num("moves") + 1).ToString());
            Del("drawOffer");

            // the end
            char next = Side(Turn);
            bool check = ChessRules.InCheck(nb, next);
            bool any = ChessRules.HasAnyLegalMove(nb, next, Ep(), Cast());
            var hist = Attr("hist").Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
            string key = Key();
            hist.Add(key);
            Set("hist", string.Join(";", hist.TakeLast(120)));
            Set("san", san + (check ? (any ? "+" : "#") : ""));
            Ev(capture ? "take" : "move", Color(piece.Color), Attr("san"));
            if (!any) End(check ? "mate" : "stalemate", check ? Color(piece.Color) : "");
            else if (hist.Count(h => h == key) >= 3) End("repetition", "");
            else if (Num("half") >= 100) End("fifty", "");
            else if (ChessRules.DeadPosition(nb)) End("dead", "");
        }

        /// <summary>The move as in a score sheet: Nf3, exd5, O-O, e8=Q (the file or rank of the piece when two could go there).</summary>
        private string San(ChessRules.Piece?[,] b, int fc, int fr, ChessRules.Move m)
        {
            if (m.Castle == 'K') return "O-O";
            if (m.Castle == 'Q') return "O-O-O";
            var p = b[fc, fr]!.Value;
            bool capture = b[m.ToC, m.ToR] != null || m.EnPassant;
            string to = $"{(char)('a' + m.ToC)}{m.ToR + 1}";
            if (p.Type == 'P') return (capture ? $"{(char)('a' + fc)}x" : "") + to + (m.Promote ? "=" + m.PromoteTo : "");
            var twins = ChessRules.AllMoves(b, p.Color, Ep(), Cast())
                .Where(x => (x.c, x.r) != (fc, fr) && b[x.c, x.r]!.Value.Type == p.Type && x.m.ToC == m.ToC && x.m.ToR == m.ToR).ToList();
            string from = twins.Count == 0 ? "" : twins.All(x => x.c != fc) ? ((char)('a' + fc)).ToString() : (fr + 1).ToString();
            return p.Type + from + (capture ? "x" : "") + to;
        }

        protected override Task<bool> IsEndGame() => Task.FromResult(Over);

        // ============================ the bot ============================
        // A 3-ply search (ChessRules.ChooseBestMove): it takes free material, keeps its pieces safe, finds short mates.
        public override bool IsAITurn(PlayerData player) => !Over && player.GetStringAttribute("type") == Turn;

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            var choice = ChessRules.ChooseBestMove(Board(), Side(player.GetStringAttribute("type")), Ep(), Cast(), 3, rnd);
            if (choice == null) return false;
            ApplyMove(choice.Value.c, choice.Value.r, choice.Value.m);
            await Task.CompletedTask;
            return true;
        }

        // =====================================================================================
        // THE SCREEN: the opponent's bar, the board seen from the player's side, the player's bar, what to do, the buttons.
        // A tap on one's own piece opens its moves ("pick/<c,r>": one piece at a time, in the client); a move closes them.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly ChessGameFlow g;
            private readonly List<UiNode> pops = new();
            /// <summary>The viewer's side, or White for a watcher (the board's bottom).</summary>
            private readonly string side;

            public Ui(ChessGameFlow flow, string? userId, string lang)
                : base(flow, userId, lang, flow.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList())
            {
                g = flow;
                side = me != null ? flow.GameData.Players.First(p => p.Id == me).GetStringAttribute("type") : "white";
            }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Chess", "Шахматы", "שחמט"),
                "begin" => L("Start the game", "Начать игру", "התחל משחק"),
                _ => key,
            };

            private bool Mine => me != null && !g.Over && g.Turn == side;
            private string SideName(string color) => color == "white" ? L("White", "Белые", "לבן") : L("Black", "Чёрные", "שחור");
            private PlayerData? SeatOf(string color) => g.getPlayerByAttribute("type", color);
            private static readonly Dictionary<char, string> GLYPH = new() { ['K'] = "♚", ['Q'] = "♛", ['R'] = "♜", ['B'] = "♝", ['N'] = "♞", ['P'] = "♟" };
            private static UiNode Glyph(char type, char color, string cls = "") => UiNode.T(("ch-p " + (color == 'w' ? "w" : "b") + " " + cls).Trim(), GLYPH[type] + "︎");

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui ch", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                var frame = B("ui-frame ch-frame", null, Top(), Bar(Opp(side)), BoardBox(), Bar(side), Bottom(), Voice());
                frame.Add(B("ch-pops", null, pops.ToArray()));
                return new List<UiNode> { B("ui ch", null, frame) };
            }

            protected override UiNode Top(bool score = true) => B("ui-top ch-top", null, Back(), Tv());

            // ---- a player's bar: who, their colour, what they have taken, whose move it is ----
            private UiNode Bar(string color)
            {
                var seat = SeatOf(color);
                var b = g.Board();
                // what this side has taken: the other side's pieces missing from the start
                var start = new Dictionary<char, int> { ['Q'] = 1, ['R'] = 2, ['B'] = 2, ['N'] = 2, ['P'] = 8 };
                char them = Side(Opp(color));
                var taken = B("ch-taken");
                foreach (var t in new[] { 'Q', 'R', 'B', 'N', 'P' })
                {
                    int have = 0;
                    for (int c = 0; c < 8; c++) for (int r = 0; r < 8; r++) if (b[c, r] is { } p && p.Color == them && p.Type == t) have++;
                    for (int k = have; k < start[t]; k++) taken.Add(Glyph(t, them, "sm"));
                }
                int adv = ChessRules.Evaluate(b, Side(color)) / 100;
                bool turn = !g.Over && g.Turn == color;
                return B("ch-bar" + (turn ? " turn" : "") + (color == side ? " me" : ""), null,
                    B("ch-dot " + (color == "white" ? "w" : "b")),
                    UiNode.T("ch-name", seat != null ? BaseGameFlow.PlayerDisplayName(seat) : SideName(color)),
                    turn && seat?.Type == PlayerTypeEnum.AI ? UiNode.T("ch-think", L("thinking…", "думает…", "חושב…")) : null,
                    B("ui-grow"), taken, adv > 0 ? UiNode.T("ch-adv", "+" + adv) : null);
            }

            // ---- the board ----
            private UiNode BoardBox()
            {
                var b = g.Board();
                bool flip = side == "black";
                var last = g.Attr("last").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
                char toMove = Side(g.Turn);
                bool check = !g.Over && ChessRules.InCheck(b, toMove) || g.Attr("end") == "mate";
                var board = B("ch-board");
                var grid = B("ch-grid");
                var layer = B("ch-moves-layer");
                for (int row = 0; row < 8; row++)
                    for (int col = 0; col < 8; col++)
                    {
                        int c = flip ? 7 - col : col, r = flip ? row : 7 - row;
                        var p = b[c, r];
                        bool lastSq = last.Length == 4 && (last[0] == c && last[1] == r || last[2] == c && last[3] == r);
                        bool king = check && p is { Type: 'K' } k && k.Color == toMove;
                        var sq = B("ch-sq " + ((c + r) % 2 == 0 ? "dark" : "light") + (lastSq ? " last" : "") + (king ? " check" : ""));
                        if (col == 0) sq.Add(UiNode.T("ch-rank", (r + 1).ToString()));
                        if (row == 7) sq.Add(UiNode.T("ch-file", ((char)('a' + c)).ToString()));
                        if (p != null)
                        {
                            var moves = Mine && p.Value.Color == Side(side) ? g.Moves(c, r) : new List<ChessRules.Move>();
                            if (moves.Count > 0)
                            {
                                string id = $"pick/{c},{r}";
                                var btn = Btn("ch-pick", "", null).Toggles(id);
                                btn.Text = null;
                                sq.Add(btn.Add(Glyph(p.Value.Type, p.Value.Color)));
                                layer.Add(MovesOf(id, c, r, col, row, moves, b, flip));
                            }
                            else sq.Add(Glyph(p.Value.Type, p.Value.Color));
                        }
                        grid.Add(sq);
                    }
                board.Add(grid, layer);
                return B("ch-boardbox", null, board);
            }

            private static string Cell(int i) => Pct(i * 12.5 + 6.25);

            /// <summary>A piece's moves, shown when it is tapped: its square marked, a dot on each square it may go to (a ring on a
            /// piece it takes); a pawn's move to the last rank opens the choice of what it becomes.</summary>
            private UiNode MovesOf(string id, int c, int r, int col, int row, List<ChessRules.Move> moves, ChessRules.Piece?[,] b, bool flip)
            {
                var box = B("ch-moves").SetId(id);
                box.Add(B("ch-from").Var("x", Cell(col)).Var("y", Cell(row)));
                foreach (var m in moves)
                {
                    int tcol = flip ? 7 - m.ToC : m.ToC, trow = flip ? m.ToR : 7 - m.ToR;
                    bool take = b[m.ToC, m.ToR] != null || m.EnPassant;
                    var args = new Dictionary<string, string> { { "from", $"{c},{r}" }, { "to", $"{m.ToC},{m.ToR}" } };
                    UiNode t;
                    if (m.Promote)
                    {
                        string pid = $"promo-{c}{r}{m.ToC}{m.ToR}";
                        t = Btn("ch-to" + (take ? " take" : ""), "", null).Toggles(pid);
                        pops.Add(Promotion(pid, args, b[c, r]!.Value.Color));
                    }
                    else t = Btn("ch-to" + (take ? " take" : ""), "", nameof(Move), args);
                    t.Text = null;
                    box.Add(t.Var("x", Cell(tcol)).Var("y", Cell(trow)));
                }
                return box;
            }

            private UiNode Promotion(string id, Dictionary<string, string> args, char color)
            {
                var row = B("ch-promos");
                foreach (var t in new[] { 'Q', 'R', 'B', 'N' })
                {
                    var b = Btn("ch-promo", "", nameof(Move), new Dictionary<string, string>(args) { { "promo", t.ToString() } });
                    b.Text = null;
                    row.Add(b.Add(Glyph(t, color)));
                }
                return B("ui-pop ch-sheet", null, B("ui-sheet", null, Close(id), UiNode.T("ui-h1", L("The pawn becomes…", "Пешка превращается в…", "הרגלי הופך ל…")), row)).SetId(id);
            }

            // ---- the bottom ----
            private UiNode Bottom()
            {
                var box = B("ch-act");
                if (g.Over)
                {
                    bool won = me != null && g.Attr("winnerColor") == side;
                    box.Add(UiNode.T("ch-result" + (won ? " win" : ""), g.ResultText(lang)));
                    box.Add(B("ch-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                box.Add(UiNode.T("ch-now" + (Mine ? " mine" : ""), Now()));
                if (me == null) return box;
                var btns = B("ch-btns");
                // Undo: one's own last move (against a bot: with its reply)
                var opp = SeatOf(Opp(side));
                bool lastMine = g.Num("moves") > 0 && g.Turn == Opp(side);
                bool undo = opp?.Type == PlayerTypeEnum.AI ? g.Num("moves") >= (side == "white" ? 1 : 2) && (Mine || lastMine) : lastMine;
                if (undo) btns.Add(Btn("ui-btn", L("Undo", "Отменить", "בטל"), "@undo"));
                if (g.Attr("drawOffer") == "") btns.Add(Btn("ui-btn", L("Offer a draw", "Предложить ничью", "הצע תיקו"), nameof(OfferDraw)));
                btns.Add(Btn("ui-btn", L("Resign", "Сдаться", "היכנע"), null).Toggles("resign"));
                box.Add(btns);
                pops.Add(B("ui-pop ch-sheet", null, B("ui-sheet", null, Close("resign"),
                    UiNode.T("ui-h1", L("Resign the game?", "Сдаться?", "להיכנע?")),
                    B("ch-btns", null, Btn("ui-btn primary", L("Resign", "Сдаться", "היכנע"), nameof(Resign))))).SetId("resign"));
                if (g.Attr("drawOffer") == Opp(side))
                    pops.Add(B("ch-force", null, B("ui-sheet", null,
                        UiNode.T("ui-h1", L($"{Name(opp!.Id)} offers a draw", $"{Name(opp!.Id)} предлагает ничью", $"{Name(opp!.Id)} מציע תיקו")),
                        B("ch-btns", null,
                            Btn("ui-btn primary", L("Accept", "Согласиться", "קבל"), nameof(AnswerDraw), new() { { "yes", "1" } }),
                            Btn("ui-btn", L("Play on", "Играть дальше", "המשך לשחק"), nameof(AnswerDraw), new() { { "yes", "0" } })))));
                return box;
            }

            private string Now()
            {
                var ev = g.Attr("evs").Split('|');
                string lastMove = g.Attr("san") == "" ? "" : $"{SideName(Opp(g.Turn))}: {g.Attr("san")}. ";
                string check = ChessRules.InCheck(g.Board(), Side(g.Turn)) ? L(" Check!", " Шах!", " שח!") : "";
                if (ev.Length == 3 && ev[0] == "nodraw" && ev[1] != side && me != null)
                    lastMove = L("The draw is declined. ", "От ничьей отказались. ", "התיקו נדחה. ") + lastMove;
                if (g.Attr("drawOffer") == side) return L("Your draw offer waits for an answer.", "Ваше предложение ничьей ждёт ответа.", "הצעת התיקו שלך ממתינה לתשובה.");
                if (Mine) return lastMove + L("Your move: tap a piece, then where it goes.", "Ваш ход: нажмите на фигуру, затем куда она идёт.", "תורך: הקישו על כלי, ואז לאן הוא הולך.") + check;
                var seat = SeatOf(g.Turn);
                string who = seat != null ? BaseGameFlow.PlayerDisplayName(seat) : SideName(g.Turn);
                return lastMove + L($"{SideName(g.Turn)} ({who}) to move.", $"Ход {(g.Turn == "white" ? "белых" : "чёрных")} ({who}).", $"תור {SideName(g.Turn)} ({who}).") + check;
            }
        }
    }
}
