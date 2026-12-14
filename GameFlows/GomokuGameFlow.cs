using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // =====================================================================================
    // GOMOKU (five in a row, freestyle; GomokuRules): X against O on squared paper that has no edge, X first. A mark goes on
    // any empty point; five or more of one mark in a line - across, down or on a slant - wins. A 2D game made for a phone
    // held upright: the opponent at the top, the paper (a map that moves: it fits itself, a drag or a pinch moves it), the
    // player and what to do at the bottom. The paper is the box round the marks with two free rows on every side (7 x 7
    // to start), and it only grows. The look is GameContent/games/gomoku/ui.css.
    //
    // State, in GameData.Attributes: marks ("x,y,X;x,y,O;..." in the order played; x and y any whole numbers, (0,0) the
    // middle of the first paper), box ("minx,miny,maxx,maxy": the paper), turn (X | O), last ("x,y"), moves (marks
    // played), win ("x1,y1,x2,y2": the ends of the winning line), end (five | resign), over, winnerColor.
    // =====================================================================================
    public class GomokuGameFlow : BoardGameFlow
    {
        public override string? Css => "gomoku/ui.css";
        public GomokuGameFlow(GameData gameData) : base(gameData) { gameData.GameType = GameTypeEnum.GOMOKU; }

        private const int INIT = 3;     // the first paper: -3..3 each way (7 x 7)
        private const int MARGIN = 2;   // free rows kept round the marks

        protected override Task Create()
        {
            new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "X");
            new PlayerData(GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }.AddAttribute("type", "O");
            return Task.CompletedTask;
        }

        protected override Task Setup() => Task.CompletedTask;

        protected override Task StartGame()
        {
            foreach (var k in new[] { "marks", "last", "win", "end", "over", "winnerColor", "result" }) Del(k);
            Set("turn", "X"); Set("moves", "0"); Set("box", $"{-INIT},{-INIT},{INIT},{INIT}");
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;

        public override string ResultText(string lang)
        {
            string w = Attr("winnerColor"), l = w == "X" ? "O" : "X";
            string Who(string side) { var p = getPlayerByAttribute("type", side); return p != null ? PlayerDisplayName(p) : side; }
            return Attr("end") == "resign"
                ? T(lang, $"{Who(l)} resigns: {Who(w)} wins!", $"{Who(l)} сдаётся: {Who(w)} побеждает!", $"{Who(l)} נכנע: {Who(w)} ניצח!")
                : T(lang, $"Five in a row: {Who(w)} wins!", $"Пять в ряд: {Who(w)} побеждает!", $"חמש בשורה: {Who(w)} ניצח!");
        }

        // ============================ state helpers ============================
        private string Attr(string k) => GameData.Attributes.GetValueOrDefault(k, "") ?? "";
        private void Set(string k, string v) => GameData.Attributes[k] = v;
        private void Del(string k) => GameData.Attributes.Remove(k);
        private int Num(string k) => int.TryParse(Attr(k), out var v) ? v : 0;
        private bool Over => GameData.Attributes.ContainsKey("over");
        private static string Opp(string mark) => mark == "X" ? "O" : "X";

        /// <summary>The marks as the rules see them: X is 'b', O is 'w'.</summary>
        private Dictionary<(int, int), char> Marks()
        {
            var m = new Dictionary<(int, int), char>();
            foreach (var p in Attr("marks").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split(',')))
                m[(int.Parse(p[0]), int.Parse(p[1]))] = p[2] == "X" ? 'b' : 'w';
            return m;
        }
        private (int minx, int miny, int maxx, int maxy) Box()
        {
            var b = Attr("box").Split(',').Select(int.Parse).ToArray();
            return (b[0], b[1], b[2], b[3]);
        }

        // ============================ the moves ============================
        /// <summary>A mark on an empty point of the paper (args x, y).</summary>
        [GameAction]
        public async Task Place(ExecuteActionData d)
        {
            var box = Box();
            if (!Over && CallerToMove(d) && int.TryParse(Arg(d, "x"), out var x) && int.TryParse(Arg(d, "y"), out var y)
                && x >= box.minx && x <= box.maxx && y >= box.miny && y <= box.maxy && !Marks().ContainsKey((x, y)))
                PlaceAt(x, y);
            await Task.CompletedTask;
        }

        [GameAction]
        public async Task Resign(ExecuteActionData d)
        {
            if (!Over && ControlsSeat(d, d.Player))
            {
                Set("over", "1"); Set("end", "resign"); Set("winnerColor", Opp(d.Player!.GetStringAttribute("type")));
            }
            await Task.CompletedTask;
        }

        private static string Arg(ExecuteActionData d, string key) => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";

        /// <summary>The mark placed; five or more in a line wins; otherwise the paper grows round it and the turn passes.</summary>
        private void PlaceAt(int x, int y)
        {
            SaveUndoPoint();
            string mark = Turn;
            Set("marks", (Attr("marks") == "" ? "" : Attr("marks") + ";") + $"{x},{y},{mark}");
            Set("last", $"{x},{y}");
            Set("moves", (Num("moves") + 1).ToString());
            var b = Box();
            Set("box", $"{Math.Min(b.minx, x - MARGIN)},{Math.Min(b.miny, y - MARGIN)},{Math.Max(b.maxx, x + MARGIN)},{Math.Max(b.maxy, y + MARGIN)}");
            var line = GomokuRules.WinningLine(Marks(), x, y, mark == "X" ? 'b' : 'w');
            if (line is { } l)
            {
                Set("win", $"{l.Item1.sx},{l.Item1.sy},{l.Item2.ex},{l.Item2.ey}");
                Set("over", "1"); Set("end", "five"); Set("winnerColor", mark);
                return;
            }
            Set("turn", Opp(mark));
        }

        protected override Task<bool> IsEndGame() => Task.FromResult(Over);

        // ============================ the bot ============================
        // GomokuRules.ChooseMove over the points within two of a mark: its own five first, then the strongest of attack and
        // defence (an open four, a four, an open three ...). The first mark goes in the middle.
        public override bool IsAITurn(PlayerData player) => !Over && player.GetStringAttribute("type") == Turn;

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            var map = Marks();
            (int x, int y)? at = (0, 0);
            if (map.Count > 0)
            {
                var cand = new HashSet<(int x, int y)>();
                foreach (var (x, y) in map.Keys)
                    for (int dx = -2; dx <= 2; dx++)
                        for (int dy = -2; dy <= 2; dy++)
                            if (!map.ContainsKey((x + dx, y + dy))) cand.Add((x + dx, y + dy));
                at = GomokuRules.ChooseMove(map, player.GetStringAttribute("type") == "X" ? 'b' : 'w', cand);
            }
            if (at == null) return false;
            PlaceAt(at.Value.x, at.Value.y);
            await Task.CompletedTask;
            return true;
        }

        // =====================================================================================
        // THE SCREEN: the opponent's bar, the paper (a "ui-pan"), the player's bar, what to do, the buttons.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly GomokuGameFlow g;
            private readonly List<UiNode> pops = new();
            /// <summary>The viewer's mark, or X for a watcher.</summary>
            private readonly string side;

            public Ui(GomokuGameFlow flow, string? userId, string lang)
                : base(flow, userId, lang, flow.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList())
            {
                g = flow;
                side = me != null ? flow.GameData.Players.First(p => p.Id == me).GetStringAttribute("type") : "X";
            }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Gomoku", "Гомоку", "גומוקו"),
                "begin" => L("Start the game", "Начать игру", "התחל משחק"),
                _ => key,
            };

            private bool Mine => me != null && !g.Over && g.Turn == side;
            private PlayerData? SeatOf(string mark) => g.getPlayerByAttribute("type", mark);
            private UiNode Mark(string mark, string cls = "") => B(("gm-m " + (mark == "X" ? "x" : "o") + " " + cls).Trim());

            public List<UiNode> Build()
            {
                if (!started)
                {
                    var room = WaitingRoom();
                    room.Add(Voice());
                    return new List<UiNode> { B("ui gm", null, B("ui-frame", null, Columns(room).ToArray())) };
                }
                var frame = B("ui-frame gm-frame", null, Top(), Bar(Opp(side)), Paper(), Bar(side), Bottom(), Voice());
                frame.Add(B("gm-pops", null, pops.ToArray()));
                return new List<UiNode> { B("ui gm", null, frame) };
            }

            protected override UiNode Top(bool score = true) => B("ui-top gm-top", null, Back(), Tv());

            // ---- a player's bar: their mark, who, whose move it is ----
            private UiNode Bar(string mark)
            {
                var seat = SeatOf(mark);
                bool turn = !g.Over && g.Turn == mark;
                return B("gm-bar" + (turn ? " turn" : "") + (mark == side ? " me" : ""), null,
                    Mark(mark, "sm"),
                    UiNode.T("gm-name", seat != null ? BaseGameFlow.PlayerDisplayName(seat) : mark),
                    turn && seat?.Type == PlayerTypeEnum.AI ? UiNode.T("gm-think", L("thinking…", "думает…", "חושב…")) : null);
            }

            // ---- the paper: a square a point; the marks, the last one ringed, the winning line marked; a tap on an empty
            // point places (the player to move) ----
            private UiNode Paper()
            {
                var (minx, miny, maxx, maxy) = g.Box();
                var marks = g.Marks();
                string last = g.Attr("last");
                var win = new HashSet<(int, int)>();
                var wl = g.Attr("win").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
                if (wl.Length == 4)
                {
                    int sx = Math.Sign(wl[2] - wl[0]), sy = Math.Sign(wl[3] - wl[1]);
                    for (int x = wl[0], y = wl[1]; ; x += sx, y += sy) { win.Add((x, y)); if (x == wl[2] && y == wl[3]) break; }
                }
                var grid = B("gm-board").Var("w", (maxx - minx + 1).ToString()).Var("h", (maxy - miny + 1).ToString());
                for (int y = miny; y <= maxy; y++)
                    for (int x = minx; x <= maxx; x++)
                    {
                        var pt = B("gm-pt" + (x == 0 && y == 0 ? " mid" : ""));
                        if (marks.TryGetValue((x, y), out var m))
                            pt.Add(Mark(m == 'b' ? "X" : "O", ($"{x},{y}" == last ? "last" : "") + (win.Contains((x, y)) ? " win" : "")));
                        else if (Mine)
                        {
                            var t = Btn("gm-to", "", nameof(Place), new() { { "x", x.ToString() }, { "y", y.ToString() } });
                            t.Text = null;
                            pt.Add(t);
                        }
                        grid.Add(pt);
                    }
                return B("gm-map ui-pan", null, grid, Btn("gm-fit", "⤢", "@fit"));
            }

            // ---- the bottom ----
            private UiNode Bottom()
            {
                var box = B("gm-act");
                if (g.Over)
                {
                    bool won = me != null && g.Attr("winnerColor") == side;
                    box.Add(UiNode.T("gm-result" + (won ? " win" : ""), g.ResultText(lang)));
                    box.Add(B("gm-btns", null,
                        host ? Btn("ui-btn primary", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")));
                    return box;
                }
                box.Add(UiNode.T("gm-now" + (Mine ? " mine" : ""), Now()));
                if (me == null) return box;
                var btns = B("gm-btns");
                // Undo: one's own last mark (against a bot: with its reply)
                var opp = SeatOf(Opp(side));
                bool lastMine = g.Num("moves") > 0 && g.Turn == Opp(side);
                bool undo = opp?.Type == PlayerTypeEnum.AI ? g.Num("moves") >= (side == "X" ? 1 : 2) && (Mine || lastMine) : lastMine;
                if (undo) btns.Add(Btn("ui-btn", L("Undo", "Отменить", "בטל"), "@undo"));
                btns.Add(Btn("ui-btn", L("Resign", "Сдаться", "היכנע"), null).Toggles("resign"));
                box.Add(btns);
                pops.Add(B("ui-pop gm-sheet", null, B("ui-sheet", null, Close("resign"),
                    UiNode.T("ui-h1", L("Resign the game?", "Сдаться?", "להיכנע?")),
                    B("gm-btns", null, Btn("ui-btn primary", L("Resign", "Сдаться", "היכנע"), nameof(Resign))))).SetId("resign"));
                return box;
            }

            private string Now()
            {
                if (Mine) return L($"Your move ({side}): tap an empty point. Five in a row wins.", $"Ваш ход ({side}): нажмите на пустую точку. Пять в ряд побеждают.", $"תורך ({side}): הקישו על נקודה ריקה. חמש בשורה מנצחות.");
                var seat = SeatOf(g.Turn);
                string who = seat != null ? BaseGameFlow.PlayerDisplayName(seat) : g.Turn;
                return L($"{g.Turn} ({who}) to move.", $"Ход {g.Turn} ({who}).", $"תור {g.Turn} ({who}).");
            }
        }
    }
}
