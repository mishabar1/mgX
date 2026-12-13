using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // What the screens of the 2D table games share: the builders of the nodes (Entities/UiNode.cs)
    // with the classes of GameContent/games/resistance/ui.css, a player's tile, the ring of players
    // round the middle, the waiting room, the locked side of a secret, the sheets over the screen.
    // A game's own Ui adds its phases: The Resistance (and Avalon on it), One Night Werewolf.
    public abstract class TableUi
    {
        protected readonly BaseGameFlow flow;
        protected readonly string? userId;
        protected readonly string lang;
        /// <summary>The seats in play, in order.</summary>
        protected readonly List<string> occ;
        protected readonly int n;
        /// <summary>The viewer's seat in the game, or null for a spectator.</summary>
        protected readonly string? me;
        protected readonly bool host;
        protected readonly bool started;

        protected TableUi(BaseGameFlow flow, string? userId, string lang, List<string> seats)
        {
            this.flow = flow; this.userId = userId; this.lang = lang;
            occ = seats; n = occ.Count;
            host = userId != null && userId == flow.GameData.CreatorId;
            started = flow.GameData.GameStatus == GameStatusEnum.PLAY || flow.GameData.GameStatus == GameStatusEnum.ENDED;
            var seat = userId == null ? null
                : flow.GameData.Players.FirstOrDefault(p => p.Type == PlayerTypeEnum.HUMAN && p.User?.Id == userId)?.Id;
            me = seat != null && occ.Contains(seat) ? seat : null;
        }

        protected string L(string en, string ru, string he) => BaseGameFlow.T(lang, en, ru, he);
        protected string Name(string id)
        {
            var p = flow.GameData.Players.Find(x => x.Id == id);
            return p != null ? BaseGameFlow.PlayerDisplayName(p) : "?";
        }
        protected bool IsBot(string id) => flow.GameData.Players.Find(p => p.Id == id)?.Type == PlayerTypeEnum.AI;

        /// <summary>The texts the shared parts need in the game's own words: "lobbyTitle", "begin", "eyesOnly" ({0} = the player), "classified".</summary>
        protected virtual string Tx(string key) => key;
        /// <summary>The line at the top of every screen.</summary>
        protected abstract UiNode Top(bool score = true);
        /// <summary>The waiting room's own controls for the host (a game's options). None here.</summary>
        protected virtual UiNode? LobbyOptions() => null;
        /// <summary>Why the game cannot start yet although enough players sit (shown on the start button). Null: it can.</summary>
        protected virtual string? StartBlocker(int players) => null;
        /// <summary>A class on a player's tile for something the whole table knows about that player.</summary>
        protected virtual string TileClass(string id) => "";

        protected static UiNode B(string cls, string? text = null, params UiNode?[] kids)
        {
            var b = UiNode.Box(cls, kids);
            b.Text = text;
            return b;
        }
        protected static UiNode Ic(string name, string cls = "") => UiNode.Box(("ic ic-" + name + " " + cls).Trim());
        protected static UiNode Label(string text) => UiNode.T("ui-label", text);
        protected static UiNode Rule(string text) => B("ui-rule", null, Label(text));
        protected static UiNode Btn(string cls, string text, string? action, Dictionary<string, string>? args = null, bool disabled = false)
            => new UiNode { Type = "button", Class = cls, Text = text, Action = action, Args = args, Disabled = disabled };
        protected static UiNode Mark(bool yes) => B("ui-b mark " + (yes ? "yes" : "no"), null, Ic(yes ? "check" : "x"));
        protected static string Pct(double v) => v.ToString("0.#", CultureInfo.InvariantCulture) + "%";

        protected static string Initials(string name)
        {
            var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "?";
            var s = parts.Length == 1 ? parts[0].Substring(0, Math.Min(2, parts[0].Length))
                                      : parts[0].Substring(0, 1) + parts[1].Substring(0, 1);
            return s.ToUpperInvariant();
        }

        // The tile that stands for a player: initials on that seat's own colour; a bot's is the animal of
        // its name in the colour of its name (the seat's "look": "<animal>|<hex>").
        protected static UiNode AvTile(PlayerData? p, string initials, string hue)
        {
            var look = (p?.Attributes?.GetValueOrDefault("look") ?? "").Split('|');
            return look.Length == 2
                ? B("ui-av animal", null, B("ui-pic", null, B(""))).Var("pic", $"url(/heads/animals/{look[0]}.face.webp)").Var("c", look[1])
                : B("ui-av", initials).Var("h", hue);
        }

        protected virtual UiNode Av(string id, bool crown = false, UiNode? mark = null)
        {
            int i = Math.Max(0, occ.IndexOf(id));
            var seat = flow.GameData.Players.FirstOrDefault(p => p.Id == id);
            var av = AvTile(seat, Initials(Name(id)), ((i * 360 / Math.Max(1, n)) + 24).ToString());
            if (crown) av.Add(B("ui-b crown", null, Ic("crown")));
            if (IsBot(id) && !av.Class!.Contains("animal")) av.Add(B("ui-b bot", null, Ic("bot")));
            if (mark != null) av.Add(mark);
            return av;
        }

        protected UiNode Player(string id, string cls = "", bool crown = false, UiNode? mark = null, string? action = null, Dictionary<string, string>? args = null)
        {
            var p = action == null ? B("ui-pl") : Btn("ui-pl", "", action, args ?? new() { { "seat", id } });
            p.Text = null;
            p.Class = string.Join(" ", new[] { "ui-pl", id == me ? "me" : "", TileClass(id), cls }.Where(x => x != ""));
            return p.Add(Av(id, crown, mark), UiNode.T("ui-pl-n", Name(id)));
        }

        /// <summary>The way back to the games list: a button of the top line, on every screen.</summary>
        protected static UiNode Back()
        {
            var back = Btn("ui-ibtn ui-backbtn", "", "@back");
            back.Text = null;
            return back.Add(Ic("back"));
        }

        protected UiNode Voice() => B("ui-voice", null, new UiNode { Type = "voice" });

        /// <summary>The host's button on the top line while the game plays: show this table on a TV as well (the platform's sheet).</summary>
        protected UiNode? Tv()
        {
            if (!host || !started) return null;
            var tv = Btn("ui-ibtn ui-tvbtn", "", "@tv");
            tv.Text = null;
            return tv.Add(Ic("tv"));
        }

        /// <summary>The "what now" line: what this player can do now, and what moves the game on.</summary>
        protected UiNode NowLine(string now, string? next)
            => B("ui-now", null, UiNode.T("ui-now-do", now), next == null ? null : UiNode.T("ui-now-next", next));

        protected UiNode Chips(IEnumerable<string> ids, Func<string, bool> on)
            => B("ui-chips", null, ids.Select(id => (UiNode?)UiNode.T("ui-chip" + (on(id) ? " on" : ""), Name(id))).ToArray());

        // ---- before the game ----
        protected virtual List<UiNode?> WaitingRoom()
        {
            var seated = flow.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).ToList();
            var free = flow.GameData.Players.FirstOrDefault(p => p.Type == PlayerTypeEnum.EMPTY_SEAT);
            bool iSit = userId != null && seated.Any(p => p.User?.Id == userId);
            Dictionary<string, string> Seat(PlayerData p) => new() { { "seat", p.Id } };

            var list = B("ui-list");
            for (int i = 0; i < seated.Count; i++)
            {
                var p = seated[i];
                bool mine = userId != null && p.User?.Id == userId, bot = p.Type == PlayerTypeEnum.AI;
                bool isHost = p.User?.Id != null && p.User.Id == flow.GameData.CreatorId;
                var av = AvTile(p, Initials(BaseGameFlow.PlayerDisplayName(p)), ((i * 360 / Math.Max(1, seated.Count)) + 24).ToString());
                var row = B("ui-seat", null, av, UiNode.T("ui-seat-n", BaseGameFlow.PlayerDisplayName(p)),
                    mine ? UiNode.T("ui-tag dim", L("You", "Вы", "אתה")) : null,
                    B("ui-grow"),
                    UiNode.T("ui-tag", isHost ? L("Host", "Ведущий", "מארח") : bot ? L("Bot", "Бот", "בוט") : L("Ready", "Готов", "מוכן")));
                if ((host && !mine) || (mine && !host))
                {
                    var x = Btn("ui-x", "", "@leave", Seat(p));
                    x.Text = null;
                    row.Add(x.Add(Ic("close")));
                }
                list.Add(row);
            }
            // while a seat is free: a link to this table and its QR code, for the people around you
            if (free != null && userId != null)
                list.Add(Btn("ui-invite", L("Invite friends", "Пригласить друзей", "הזמינו חברים"), "@invite").Add(Ic("invite")));

            var s = new List<UiNode?>
            {
                Top(false),
                Label(L("Waiting room", "Комната ожидания", "חדר המתנה")),
                UiNode.T("ui-h1", Tx("lobbyTitle")),
                UiNode.T("ui-p", L($"Players: {seated.Count} · {flow.MinPlayers}–{flow.GameData.Players.Count} to start",
                                   $"Игроков: {seated.Count} · для начала нужно {flow.MinPlayers}–{flow.GameData.Players.Count}",
                                   $"שחקנים: {seated.Count} · צריך {flow.MinPlayers} עד {flow.GameData.Players.Count} כדי להתחיל")),
                LobbyOptions() is { } options ? B("ui-lobbyopts", null, options) : null,   // the side column, under the title; a narrow screen shows it after the seats (ui.css)
                list, B("ui-grow"),
            };

            if (host)
            {
                bool voice = flow.GameData.Attributes.ContainsKey("allowVoice");
                var mic = Btn("ui-tool" + (voice ? " on" : ""), voice ? L("Voice chat: on", "Голосовой чат: включён", "שיחה קולית: פועלת")
                                                                     : L("Voice chat: off", "Голосовой чат: выключен", "שיחה קולית: כבויה"),
                              "@voice", new() { { "on", voice ? "0" : "1" } }).Add(Ic("mic"));
                var bot = free == null ? null : Btn("ui-tool", L("Add a bot", "Добавить бота", "הוסף בוט"), "@ai", Seat(free)).Add(Ic("bot"));
                var tv = Btn("ui-tool", L("Add a TV", "Добавить ТВ", "הוסף טלוויזיה"), "@tv").Add(Ic("tv"));   // the table on a big screen (TV mode)
                s.Add(B("ui-tools", null, mic, bot, tv));
                int missing = flow.MinPlayers - seated.Count;
                string? wait = missing > 0 ? L($"{missing} more to start", $"Нужно ещё: {missing}", $"חסרים עוד {missing}") : StartBlocker(seated.Count);
                s.Add(wait == null
                    ? Btn("ui-btn primary", Tx("begin"), "@start")
                    : Btn("ui-btn primary", wait, null, null, true));
            }
            else
            {
                if (!iSit && free != null && userId != null)
                    s.Add(Btn("ui-btn primary", L("Join", "Присоединиться", "הצטרף"), "@join", Seat(free)));
                var hostSeat = flow.GameData.Players.FirstOrDefault(p => p.User?.Id != null && p.User.Id == flow.GameData.CreatorId);
                string hostName = hostSeat == null ? "" : BaseGameFlow.PlayerDisplayName(hostSeat);
                s.Add(B("ui-status", hostSeat == null || !iSit   // the bots and the start are the host's: said to a player who sits; a watcher (a TV) just waits
                    ? (hostSeat == null ? L("Waiting for the host to start the game.", "Ждём, пока ведущий начнёт игру.", "ממתינים שהמארח יתחיל את המשחק.")
                                        : L($"Waiting for {hostName} to start the game.", $"Ждём, пока {hostName} начнёт игру.", $"ממתינים ש{hostName} יתחיל את המשחק."))
                    : L($"{hostName} is the host: only the host adds bots and starts the game.", $"{hostName} — ведущий: только ведущий добавляет ботов и начинает игру.", $"{hostName} הוא המארח: רק המארח מוסיף בוטים ומתחיל את המשחק.")));
            }
            return s;
        }

        /// <summary>The closed side of the role: a warning, and the button that opens the node with that id.</summary>
        protected UiNode Locked(string opens)
            => B("ui-center ui-locked", null,
                Label(string.Format(Tx("eyesOnly"), Name(me!))),
                Ic("lock", "ui-lock"),
                UiNode.T("ui-h1", Tx("classified")),
                UiNode.T("ui-p", L("Make sure no one is watching your screen. Reveal your role when you're ready.",
                                   "Убедитесь, что никто не смотрит на ваш экран. Откройте роль, когда будете готовы.",
                                   "ודא שאף אחד לא מסתכל על המסך שלך. חשוף את התפקיד כשתהיה מוכן.")),
                Btn("ui-btn primary narrow", L("Reveal role", "Открыть роль", "חשוף תפקיד"), null).Toggles(opens));

        // Everyone around the middle, the viewer at the bottom.
        protected UiNode Ring(Func<string, UiNode> tile, UiNode core)
        {
            int k = me != null ? occ.IndexOf(me) : 0;
            var ring = B("ui-ring n" + n);
            for (int i = 0; i < n; i++)
            {
                double a = (180 + (i - k) * 360.0 / n) * Math.PI / 180;
                ring.Add(tile(occ[i]).Var("x", Pct(50 + 40 * Math.Sin(a))).Var("y", Pct(50 - 39 * Math.Cos(a))));
            }
            return ring.Add(core);
        }

        protected static UiNode Tile(string kind, string icon, string text, string action, string key, string value,
                                   bool selected, bool dim, bool disabled = false)
        {
            var t = Btn("ui-tile " + kind + (selected ? " sel" : "") + (dim ? " dim" : ""), text, action, new() { { key, value } }, disabled);
            t.Children = new List<UiNode> { Ic(icon) };
            return t;
        }

        // ---- sheets over the screen (opened by a Toggle node; the server is not told) ----
        protected UiNode Close(string id)
        {
            var x = Btn("ui-close", "", null).Toggles(id);
            x.Text = null;
            return x.Add(Ic("close"));
        }

        // ---- the layout: the whole width of any screen ----
        static readonly string[] MainParts = { "ui-ring", "ui-center", "ui-secret", "ui-vote", "ui-list" };
        static bool Has(UiNode n, string cls) => (" " + n.Class + " ").Contains(" " + cls + " ");

        /// <summary>A screen's parts in three columns: the top line above them; then what leads up to the middle (the track,
        /// a title), the middle itself (the table, a result, the vote, the seats) and what the player does or waits on.
        /// A wide screen shows them side by side; a narrow one as one column, in the same order (ui.css, .ui-cols).</summary>
        protected static List<UiNode?> Columns(List<UiNode?> body)
        {
            var parts = body.Where(x => x != null).Select(x => x!).ToList();
            var head = parts.Count > 0 && Has(parts[0], "ui-top") ? parts[0] : null;
            if (head != null) parts.RemoveAt(0);
            int main = parts.FindIndex(x => MainParts.Any(c => Has(x, c)));
            var side = main < 0 ? new List<UiNode>() : parts.Take(main).ToList();
            var middle = main < 0 ? parts : new List<UiNode> { parts[main] };
            var act = main < 0 ? new List<UiNode>() : parts.Skip(main + 1).ToList();
            UiNode Col(string cls, List<UiNode> kids) => B(cls, null, kids.Select(k => (UiNode?)k).ToArray());
            return new List<UiNode?> { head, B("ui-cols", null, Col("ui-side", side), Col("ui-main", middle), Col("ui-act", act)) };
        }

        protected UiNode Line(string id, bool crown = false, UiNode? mark = null, UiNode? side = null)
            => B("ui-line", null, Av(id, false, mark), crown ? Ic("crown", "ui-amber") : null, UiNode.T("ui-seat-n", Name(id)), side);

    }
}
