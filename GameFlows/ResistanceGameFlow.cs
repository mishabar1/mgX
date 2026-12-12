
using System;
using System.Collections.Generic;
using System.Linq;
using MG.Server.Controllers;
using MG.Server.Database;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // The Resistance — a hidden-role social-deduction game (base game, 5..10 players).
    //
    // Players are secretly RESISTANCE or SPY. Over up to 5 rounds, the current Leader proposes a
    // mission Team; everyone votes to approve/reject it (5 consecutive rejects in one round = spies
    // win). If approved, the team members secretly play Success/Fail cards (resistance MUST play
    // Success; spies may sabotage). 3 successful missions = resistance win; 3 failed = spies win.
    //
    // A 2D game: there is no scene. All state lives in GameData.Attributes, and each viewer's whole
    // screen is built for them, in their language, by Screen2D.
    public class ResistanceGameFlow : BaseGameFlow
    {
        private const int MAXSEATS = 10;
        public override int MinPlayers => 5;

        // ===================== SECRECY =====================
        // Each viewer gets their own copy of the game with the other seats' secrets removed
        // (BaseGameFlow.RedactFor), and a screen that says only what that seat may know.
        public override bool HasHiddenInfo => true;

        /// <summary>Per-seat secrets: your own role is yours to see; nobody else's is.</summary>
        private static readonly string[] SeatSecrets =
        {
            "role:",   // "spy" | "resistance"
            "mcard:",  // mission success/sabotage card; only the FAIL COUNT is ever public
        };

        public override void RedactFor(GameData view, string? userId)
        {
            // Game over: everything is public. The end screen shows every role.
            if (view.GameStatus == GameStatusEnum.ENDED
                || view.Attributes?.GetValueOrDefault("over") == "1") return;

            RedactOtherSeatKeys(view, SeatSecrets, SeatIdsOf(view, userId));
            // Team approve/reject votes ("vote:") stay public on purpose — in Resistance they are
            // revealed simultaneously and the discussion depends on them.
        }

        public ResistanceGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.RESISTANCE;
        }

        private static string Arg(ExecuteActionData d, string key)
            => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";

        // ============================ rules tables ============================
        // Spies by total player count (5..10): 2,2,3,3,3,4.
        private static int SpyCount(int n) => n switch { 5 => 2, 6 => 2, 7 => 3, 8 => 3, 9 => 3, 10 => 4, _ => Math.Max(1, n / 3) };

        // Team size per mission (1..5), indexed by player count. Rows from the rulebook table.
        private static readonly Dictionary<int, int[]> TEAM = new()
        {
            { 5,  new[] { 2, 3, 2, 3, 3 } },
            { 6,  new[] { 2, 3, 4, 3, 4 } },
            { 7,  new[] { 2, 3, 3, 4, 4 } },
            { 8,  new[] { 3, 4, 4, 5, 5 } },
            { 9,  new[] { 3, 4, 4, 5, 5 } },
            { 10, new[] { 3, 4, 4, 5, 5 } },
        };
        private static int TeamSize(int n, int mission)
        {
            var row = TEAM.TryGetValue(n, out var r) ? r : TEAM[Math.Clamp(n, 5, 10)];
            return row[Math.Clamp(mission, 1, 5) - 1];
        }
        // Mission 4 in games of 7+ needs TWO sabotages to fail.
        private static int FailsNeeded(int n, int mission) => (mission == 4 && n >= 7) ? 2 : 1;

        // ============================ lifecycle ============================
        protected override Task Create()
        {
            // Ten seats; only the occupied ones play (minimum 5).
            for (int i = 0; i < MAXSEATS; i++)
                new PlayerData(this.GameData) { Type = PlayerTypeEnum.EMPTY_SEAT };

            // Whoever opens the room is in it.
            var host = DataRepository.Singleton?.Users.Find(u => u.Id == GameData.CreatorId);
            if (host != null)
            {
                GameData.Players[0].User = host;
                GameData.Players[0].Type = PlayerTypeEnum.HUMAN;
            }
            return Task.CompletedTask;
        }

        protected override Task Setup() => Task.CompletedTask;

        protected override Task StartGame()
        {
            var rnd = new Random();
            var seats = Occupied();
            int n = seats.Count;

            // Secret roles: SpyCount(n) spies, the rest resistance; shuffled onto the seats.
            int spies = SpyCount(n);
            var roles = Enumerable.Repeat("spy", spies).Concat(Enumerable.Repeat("resistance", n - spies)).ToList();
            for (int i = roles.Count - 1; i > 0; i--) { int j = rnd.Next(i + 1); (roles[i], roles[j]) = (roles[j], roles[i]); }
            for (int i = 0; i < n; i++) GameData.Attributes["role:" + seats[i]] = roles[i];

            GameData.Attributes["order"] = string.Join(",", seats);
            GameData.Attributes["mnum"] = "1";
            GameData.Attributes["voteTrack"] = "0";
            GameData.Attributes["results"] = "";
            GameData.Attributes["hist"] = "";
            GameData.Attributes["leader"] = seats[rnd.Next(n)];
            GameData.Attributes["phase"] = "reveal";
            ClearRoundState();
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;
        protected override Task<bool> IsEndGame() => Task.FromResult(GameData.Attributes.ContainsKey("over"));

        protected override List<PlayerData> GetGameWinners()
        {
            var ids = GameData.Attributes.GetValueOrDefault("winnerIds", "");
            if (string.IsNullOrEmpty(ids)) return new List<PlayerData>();
            var set = ids.Split(',').ToHashSet();
            return GameData.Players.Where(p => set.Contains(p.Id)).ToList();
        }

        // ============================ player actions ============================
        [GameAction] public async Task Ready(ExecuteActionData d)       { DoAck(d.Player!.Id); await Task.CompletedTask; }
        [GameAction] public async Task ToggleTeam(ExecuteActionData d)   { DoToggleTeam(d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }
        [GameAction] public async Task ProposeTeam(ExecuteActionData d)  { DoPropose(d.Player!.Id); await Task.CompletedTask; }
        [GameAction] public async Task Vote(ExecuteActionData d)         { DoVote(d.Player!.Id, Arg(d, "vote") == "approve"); await Task.CompletedTask; }
        [GameAction] public async Task Mission(ExecuteActionData d)      { DoMission(d.Player!.Id, Arg(d, "card") == "fail"); await Task.CompletedTask; }

        // ============================ AI ============================
        public override bool IsAITurn(PlayerData player)
        {
            if (GameData.Attributes.ContainsKey("over")) return false;
            var id = player.Id;
            switch (Phase)
            {
                case "reveal":  return GameData.Attributes.GetValueOrDefault("ack:" + id) != "1";
                case "team":    return id == Leader;
                case "vote":    return IsOccupied(id) && !GameData.Attributes.ContainsKey("vote:" + id);
                case "mission": return Team.Contains(id) && !GameData.Attributes.ContainsKey("mcard:" + id);
                default:        return false;
            }
        }

        public override async Task<bool> PlayAI(PlayerData player, Random rnd)
        {
            await Task.CompletedTask;
            if (!IsAITurn(player)) return false;
            var id = player.Id;
            switch (Phase)
            {
                case "reveal":
                    DoAck(id);
                    break;
                case "team":
                    GameData.Attributes["team"] = string.Join(",", AiPickTeam(id, rnd));
                    DoPropose(id);
                    break;
                case "vote":
                    DoVote(id, AiVoteApprove(id, rnd));
                    break;
                case "mission":
                    DoMission(id, AiSabotage(id, rnd));
                    break;
            }
            return true;
        }

        // Leader picks a team of the required size, always including self. A SPY leader fills at
        // random (guaranteeing a spy on the mission). A RESISTANCE leader prefers the least-suspected
        // players (those not seen on a failed mission).
        private List<string> AiPickTeam(string leaderId, Random rnd)
        {
            int size = TeamSize(Occupied().Count, MissionNum);
            var chosen = new List<string> { leaderId };
            IEnumerable<string> pool = Occupied().Where(x => x != leaderId);
            pool = IsSpy(leaderId)
                ? pool.OrderBy(_ => rnd.Next())
                : pool.OrderBy(Susp).ThenBy(_ => rnd.Next());   // trust the clean players
            foreach (var x in pool) { if (chosen.Count >= size) break; chosen.Add(x); }
            return chosen;
        }

        private bool AiVoteApprove(string id, Random rnd)
        {
            bool isSpy = IsSpy(id);
            var team = Team;
            int vt = VoteTrack;
            if (isSpy)
            {
                bool spyOnTeam = team.Any(IsSpy);
                // Approve teams that carry a spy; otherwise reject (and definitely reject to trigger
                // the 5-reject spy win when we're one away).
                if (spyOnTeam) return true;
                if (vt >= 4) return false;
                return rnd.NextDouble() < 0.2;
            }
            // Resistance: never hand spies the 5-reject win; otherwise reject any team carrying a
            // player who was on a failed mission, trust your own proposal, else usually approve.
            if (vt >= 4) return true;
            if (team.Any(x => x != id && Susp(x) > 0)) return false;
            if (id == Leader) return true;
            return rnd.NextDouble() < 0.75;
        }

        private bool AiSabotage(string id, Random rnd)
        {
            if (!IsSpy(id)) return false;                 // resistance can never sabotage
            double p = MissionNum == 1 ? 0.5 : 0.8;       // vary behaviour a little across rounds
            return rnd.NextDouble() < p;
        }

        // ============================ state mutation / rules ============================
        private void DoAck(string id)
        {
            if (Phase != "reveal" || !IsOccupied(id)) return;
            GameData.Attributes["ack:" + id] = "1";
            if (Occupied().All(x => GameData.Attributes.GetValueOrDefault("ack:" + x) == "1"))
                GameData.Attributes["phase"] = "team";
        }

        // The leader builds the team one player at a time, and the whole table watches it form.
        private void DoToggleTeam(string leaderId, string seatId)
        {
            if (Phase != "team" || leaderId != Leader || !IsOccupied(seatId)) return;
            var team = Team;
            if (!team.Remove(seatId))
            {
                if (team.Count >= TeamSize(Occupied().Count, MissionNum)) return;   // full
                team.Add(seatId);
            }
            GameData.Attributes["team"] = string.Join(",", team);
        }

        private void DoPropose(string leaderId)
        {
            if (Phase != "team" || leaderId != Leader) return;
            if (Team.Count != TeamSize(Occupied().Count, MissionNum)) return;   // not complete yet
            foreach (var id in Occupied()) GameData.Attributes.Remove("vote:" + id);
            GameData.Attributes["phase"] = "vote";
        }

        private void DoVote(string id, bool approve)
        {
            if (Phase != "vote" || !IsOccupied(id)) return;
            if (GameData.Attributes.ContainsKey("vote:" + id)) return;      // one vote each
            GameData.Attributes["vote:" + id] = approve ? "approve" : "reject";
            ResolveVoteIfComplete();
        }

        private void ResolveVoteIfComplete()
        {
            var occ = Occupied();
            if (!occ.All(x => GameData.Attributes.ContainsKey("vote:" + x))) return;   // still voting

            int approves = occ.Count(x => GameData.Attributes["vote:" + x] == "approve");
            int rejects = occ.Count - approves;
            bool approved = approves * 2 > occ.Count;                       // strict majority; tie = reject

            LogVote(approved, approves, rejects);

            if (approved)
            {
                GameData.Attributes["voteTrack"] = "0";
                GameData.Attributes["phase"] = "mission";
                foreach (var x in occ) GameData.Attributes.Remove("mcard:" + x);
            }
            else
            {
                int vt = VoteTrack + 1;
                GameData.Attributes["voteTrack"] = vt.ToString();
                if (vt >= 5) { EndWith("spy", "rejects"); return; }
                GameData.Attributes["leader"] = NextLeader();
                GameData.Attributes["team"] = "";
                foreach (var x in occ) GameData.Attributes.Remove("vote:" + x);
                GameData.Attributes["phase"] = "team";
            }
        }

        private void DoMission(string id, bool fail)
        {
            if (Phase != "mission" || !Team.Contains(id)) return;
            if (GameData.Attributes.ContainsKey("mcard:" + id)) return;
            if (fail && !IsSpy(id)) fail = false;                          // resistance always supports
            GameData.Attributes["mcard:" + id] = fail ? "fail" : "success";
            ResolveMissionIfComplete();
        }

        private void ResolveMissionIfComplete()
        {
            var team = Team;
            if (!team.All(x => GameData.Attributes.ContainsKey("mcard:" + x))) return;   // still playing

            int n = Occupied().Count, m = MissionNum;
            int fails = team.Count(x => GameData.Attributes["mcard:" + x] == "fail");
            bool success = fails < FailsNeeded(n, m);

            var results = Results;
            results.Add(success ? "S" : "F");
            GameData.Attributes["results"] = string.Join(",", results);
            // Public suspicion: everyone on a failed mission gets a mark (drives the resistance AI).
            if (!success)
                foreach (var x in team)
                    GameData.Attributes["susp:" + x] = (Susp(x) + 1).ToString();
            LogMission(m, success, fails);

            int s = results.Count(r => r == "S"), f = results.Count(r => r == "F");
            if (s >= 3) { EndWith("resistance", "missions"); return; }
            if (f >= 3) { EndWith("spy", "missions"); return; }

            // Next round.
            GameData.Attributes["mnum"] = (m + 1).ToString();
            GameData.Attributes["voteTrack"] = "0";
            GameData.Attributes["leader"] = NextLeader();
            ClearRoundState();
            GameData.Attributes["phase"] = "team";
        }

        // winnerRole: "spy" | "resistance".  reason: "missions" (three of them) | "rejects" (five teams).
        private void EndWith(string winnerRole, string reason)
        {
            GameData.Attributes["over"] = "1";
            GameData.Attributes["phase"] = "over";
            GameData.Attributes["winnerRole"] = winnerRole;
            GameData.Attributes["winReason"] = reason;
            GameData.Attributes["winnerIds"] = string.Join(",", Occupied().Where(id => Role(id) == winnerRole));
        }

        public override string ResultText(string lang)
        {
            if (!GameData.Attributes.ContainsKey("over")) return "";
            if (Attr("winnerRole") != "spy")
                return T(lang, "The Resistance wins — 3 successful missions", "Сопротивление победило — 3 успешные миссии", "המחתרת ניצחה — 3 משימות הצליחו");
            return Attr("winReason") == "rejects"
                ? T(lang, "The Spies win — 5 rejected teams", "Шпионы победили — 5 отклонённых команд", "המרגלים ניצחו — 5 צוותים נדחו")
                : T(lang, "The Spies win — 3 sabotaged missions", "Шпионы победили — 3 сорванные миссии", "המרגלים ניצחו — 3 משימות חובלו");
        }

        private void ClearRoundState()
        {
            GameData.Attributes["team"] = "";
            foreach (var id in Occupied())
            {
                GameData.Attributes.Remove("vote:" + id);
                GameData.Attributes.Remove("mcard:" + id);
            }
        }

        // ============================ history (public info) ============================
        // Votes are public in The Resistance — record who voted how so everyone can reason from it.
        // One record per line:
        //   P|mission|leaderId|teamIds(csv)|approved(1/0)|approves|rejects|votes(id:1/0 csv)
        //   M|mission|success(1/0)|sabotages
        private void LogVote(bool approved, int approves, int rejects)
        {
            var votes = string.Join(",", Occupied().Select(x =>
                x + ":" + (GameData.Attributes["vote:" + x] == "approve" ? "1" : "0")));
            AppendHist($"P|{MissionNum}|{Leader}|{string.Join(",", Team)}|{(approved ? 1 : 0)}|{approves}|{rejects}|{votes}");
        }

        private void LogMission(int m, bool success, int fails)
            => AppendHist($"M|{m}|{(success ? 1 : 0)}|{fails}");

        private void AppendHist(string rec)
        {
            var cur = GameData.Attributes.GetValueOrDefault("hist", "");
            GameData.Attributes["hist"] = string.IsNullOrEmpty(cur) ? rec : cur + "\n" + rec;
        }

        // ============================ helpers ============================
        private string Attr(string k) => GameData.Attributes.GetValueOrDefault(k, "");
        private string Phase => GameData.Attributes.GetValueOrDefault("phase", "reveal");
        private string Leader => Attr("leader");
        private int MissionNum => int.TryParse(Attr("mnum"), out var v) ? v : 1;
        private int VoteTrack => int.TryParse(Attr("voteTrack"), out var v) ? v : 0;
        private List<string> Team => Attr("team").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        private List<string> Results => Attr("results").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

        private string Role(string id) => GameData.Attributes.GetValueOrDefault("role:" + id, "resistance");
        private bool IsSpy(string id) => Role(id) == "spy";
        // How many failed missions this player has been seen on (public info, used by the AI).
        private int Susp(string id) => int.TryParse(Attr("susp:" + id), out var v) ? v : 0;

        private List<string> Occupied()
        {
            // Stable seating order once the game has started.
            var stored = Attr("order");
            if (!string.IsNullOrEmpty(stored))
                return stored.Split(',', StringSplitOptions.RemoveEmptyEntries)
                             .Where(id => GameData.Players.Any(p => p.Id == id && p.Type != PlayerTypeEnum.EMPTY_SEAT))
                             .ToList();
            return GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList();
        }

        private bool IsOccupied(string id) => Occupied().Contains(id);

        private string NextLeader()
        {
            var occ = Occupied();
            if (occ.Count == 0) return "";
            int i = occ.IndexOf(Leader);
            return occ[(i < 0 ? 0 : i + 1) % occ.Count];
        }

        private string Name(string id)
        {
            var p = GameData.Players.Find(x => x.Id == id);
            return p != null ? PlayerDisplayName(p) : "?";
        }

        private int VoteCount() => Occupied().Count(x => GameData.Attributes.ContainsKey("vote:" + x));
        private int MissionCount() => Team.Count(x => GameData.Attributes.ContainsKey("mcard:" + x));

        // =====================================================================================
        // THE SCREEN. Everything one viewer sees, in their language: every text, button and its
        // place. `me` is the viewer's seat, or null for a spectator.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang)
        {
            var me = userId == null ? null
                : GameData.Players.FirstOrDefault(p => p.Type == PlayerTypeEnum.HUMAN && p.User?.Id == userId)?.Id;
            string L(string en, string ru, string he) => T(lang, en, ru, he);

            var s = new List<UiNode> { UiNode.Title(L("THE RESISTANCE", "СОПРОТИВЛЕНИЕ", "המחתרת")) };
            var back = UiNode.Button(L("Games list", "Список игр", "רשימת המשחקים"), "@back", null, null, "ghost");

            if (GameData.GameStatus != GameStatusEnum.PLAY && GameData.GameStatus != GameStatusEnum.ENDED)
            {
                s.AddRange(WaitingRoom(userId, lang));
                s.Add(back);
                return s;
            }

            int n = Occupied().Count;
            bool over = GameData.Attributes.ContainsKey("over");
            string phase = Phase;
            if (me != null && !IsOccupied(me)) me = null;

            // ---------- the secret role ----------
            if (phase == "reveal" && !over)
            {
                int acks = Occupied().Count(x => Attr("ack:" + x) == "1");
                if (me == null || Attr("ack:" + me) == "1")
                {
                    s.Add(UiNode.Note(L($"Waiting for all agents to confirm their roles… ({acks}/{n})",
                                        $"Ждём, пока все агенты подтвердят роли… ({acks}/{n})",
                                        $"ממתינים שכל הסוכנים יאשרו את התפקיד… ({acks}/{n})")));
                }
                else
                {
                    bool spy = IsSpy(me);
                    s.Add(UiNode.Text_(spy ? L("You are a SPY", "Вы ШПИОН", "אתה מרגל") : L("You are LOYAL", "Вы ВЕРНЫ Сопротивлению", "אתה נאמן למחתרת"),
                                       spy ? "ff6b6b" : "5fd0d0", 26, "big"));
                    s.Add(UiNode.Text_(spy
                        ? L("Blend in. Sabotage missions without being caught.", "Не выдайте себя. Срывайте миссии так, чтобы вас не раскрыли.", "היטמע. חבל במשימות בלי להיתפס.")
                        : L("Find the spies through their votes and missions. Complete 3 missions to win.", "Вычислите шпионов по голосам и миссиям. Для победы нужно 3 успешные миссии.", "זהה את המרגלים לפי ההצבעות והמשימות. 3 משימות מוצלחות מביאות ניצחון.")));
                    if (spy)
                    {
                        var mates = Occupied().Where(x => x != me && IsSpy(x)).Select(Name).ToList();
                        s.Add(UiNode.Text_(L("Fellow spies: ", "Другие шпионы: ", "המרגלים האחרים: ") + string.Join(", ", mates), "ffb0b0"));
                    }
                    s.Add(UiNode.Button(L("READY", "ГОТОВ", "מוכן"), nameof(Ready), null, null, "ok big"));
                }
                return s;
            }

            // ---------- the table ----------
            s.Add(UiNode.Text_(L($"Mission {MissionNum}", $"Миссия {MissionNum}", $"משימה {MissionNum}"), "d9b98a", 18));
            s.Add(MissionTrack(n));
            s.Add(UiNode.Note(L($"Rejected teams: {VoteTrack}/5", $"Отклонённых команд: {VoteTrack}/5", $"צוותים שנדחו: {VoteTrack}/5")));
            s.Add(UiNode.Text_(L("Leader: ", "Лидер: ", "מנהיג: ") + Name(Leader), "ffe0a8", 18));

            if (over)
            {
                bool spiesWon = Attr("winnerRole") == "spy";
                s.Add(UiNode.Banner(ResultText(lang), spiesWon ? "lose" : "win"));
                s.Add(UiNode.Col(Occupied().Select(x => UiNode.Text_(
                    Name(x) + " — " + (IsSpy(x) ? L("spy", "шпион", "מרגל") : L("loyal", "верный", "נאמן")),
                    IsSpy(x) ? "ff8a80" : "7fd6d6")).ToArray()));
                if (userId != null && userId == GameData.CreatorId)
                    s.Add(UiNode.Button(L("NEW GAME", "НОВАЯ ИГРА", "משחק חדש"), "@restart", null, null, "primary big"));
            }
            else if (phase == "team")
            {
                int need = TeamSize(n, MissionNum);
                var team = Team;
                bool leading = me != null && me == Leader;
                s.Add(UiNode.Text_(L($"Team selection {team.Count}/{need}", $"Выбор команды {team.Count}/{need}", $"בחירת צוות {team.Count}/{need}"), null, 20, "big"));
                s.Add(UiNode.Row(Occupied().Select(x => new UiNode
                {
                    Type = "button", Text = Name(x), Style = team.Contains(x) ? "cur" : "ghost",
                    Action = leading ? nameof(ToggleTeam) : null, Args = new() { { "seat", x } }, Disabled = !leading,
                }).ToArray()));
                if (leading)
                    s.Add(team.Count == need
                        ? UiNode.Button(L("SEND TO VOTE", "НА ГОЛОСОВАНИЕ", "שלח להצבעה"), nameof(ProposeTeam), null, null, "primary big")
                        : new UiNode { Type = "button", Disabled = true, Style = "big",
                                       Text = L($"STILL TO SELECT: {need - team.Count}", $"ОСТАЛОСЬ ВЫБРАТЬ: {need - team.Count}", $"נותר לבחור: {need - team.Count}") });
                else
                    s.Add(UiNode.Note(L($"Waiting for {Name(Leader)} to propose a team.", $"Ждём, пока {Name(Leader)} предложит команду.", $"ממתינים ש-{Name(Leader)} יציע צוות.")));
            }
            else if (phase == "vote")
            {
                s.Add(UiNode.Text_(L($"Team proposed by {Name(Leader)}", $"Команду предложил {Name(Leader)}", $"הצוות שהציע {Name(Leader)}"), null, 20, "big"));
                s.Add(TeamRow());
                s.Add(UiNode.Note(L($"Voted {VoteCount()}/{n}", $"Проголосовали {VoteCount()}/{n}", $"הצביעו {VoteCount()}/{n}")));
                if (me != null && !GameData.Attributes.ContainsKey("vote:" + me))
                {
                    s.Add(UiNode.Text_(L("Do you approve this team?", "Одобряете эту команду?", "האם אתה מאשר את הצוות?")));
                    s.Add(UiNode.Row(
                        UiNode.Button(L("APPROVE", "ОДОБРИТЬ", "לאשר"), nameof(Vote), new() { { "vote", "approve" } }, null, "ok big"),
                        UiNode.Button(L("REJECT", "ОТКЛОНИТЬ", "לדחות"), nameof(Vote), new() { { "vote", "reject" } }, null, "no big")));
                }
            }
            else if (phase == "mission")
            {
                s.Add(UiNode.Text_(L("On the mission", "На миссии", "במשימה"), null, 20, "big"));
                s.Add(TeamRow());
                s.Add(UiNode.Note(L($"Played {MissionCount()}/{Team.Count}", $"Сыграно {MissionCount()}/{Team.Count}", $"שיחקו {MissionCount()}/{Team.Count}")));
                if (me != null && Team.Contains(me) && !GameData.Attributes.ContainsKey("mcard:" + me))
                {
                    s.Add(UiNode.Text_(L("Play your card", "Сыграйте карту", "שחק את הקלף שלך")));
                    var cards = new List<UiNode> { UiNode.Button(L("SUCCESS", "УСПЕХ", "הצלחה"), nameof(Mission), new() { { "card", "success" } }, null, "ok big") };
                    if (IsSpy(me)) cards.Add(UiNode.Button(L("SABOTAGE", "САБОТАЖ", "חבלה"), nameof(Mission), new() { { "card", "fail" } }, null, "no big"));
                    s.Add(UiNode.Row(cards.ToArray()));
                }
            }

            var hist = History(lang);
            if (hist != null) s.Add(hist);
            s.Add(back);
            return s;
        }

        // Before the game: who is in, and the buttons that seat people. Seats and the start are
        // the platform's business, so these buttons carry its "@" actions.
        private List<UiNode> WaitingRoom(string? userId, string lang)
        {
            string L(string en, string ru, string he) => T(lang, en, ru, he);
            bool host = userId != null && userId == GameData.CreatorId;
            var seated = GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).ToList();
            var free = GameData.Players.FirstOrDefault(p => p.Type == PlayerTypeEnum.EMPTY_SEAT);
            bool iSit = userId != null && seated.Any(p => p.User?.Id == userId);
            Dictionary<string, string> Seat(PlayerData p) => new() { { "seat", p.Id } };

            var s = new List<UiNode>
            {
                UiNode.Text_(L("Waiting room", "Комната ожидания", "חדר המתנה"), "d9b98a", 18),
                UiNode.Note(L($"Players: {seated.Count} · {MinPlayers}–{MAXSEATS} to start",
                              $"Игроков: {seated.Count} · для начала нужно {MinPlayers}–{MAXSEATS}",
                              $"שחקנים: {seated.Count} · צריך {MinPlayers}–{MAXSEATS} כדי להתחיל")),
            };
            foreach (var p in seated)
            {
                bool mine = userId != null && p.User?.Id == userId;
                var tags = new List<string> { PlayerDisplayName(p) };
                if (p.Type == PlayerTypeEnum.AI) tags.Add(L("bot", "бот", "בוט"));
                if (p.User?.Id != null && p.User.Id == GameData.CreatorId) tags.Add(L("host", "ведущий", "מארח"));
                if (mine) tags.Add(L("you", "вы", "אתה"));
                var row = UiNode.Row(UiNode.Text_(string.Join(" · ", tags), null, 17));
                if (host || mine) row.Add(UiNode.Button("✕", "@leave", Seat(p), null, "ghost"));
                s.Add(row);
            }

            if (!iSit && free != null && userId != null)
                s.Add(UiNode.Button(L("JOIN", "ПРИСОЕДИНИТЬСЯ", "הצטרף"), "@join", Seat(free), null, "ok big"));
            if (!host)
            {
                s.Add(UiNode.Note(L("Waiting for the host to start.", "Ждём, пока ведущий начнёт.", "ממתינים שהמארח יתחיל.")));
                return s;
            }

            if (free != null)
                s.Add(UiNode.Button(L("ADD A BOT", "ДОБАВИТЬ БОТА", "הוסף בוט"), "@ai", Seat(free), null, "ghost"));
            bool voice = GameData.Attributes.ContainsKey("allowVoice");
            s.Add(UiNode.Button(voice ? L("Voice chat: on", "Голосовой чат: включён", "שיחה קולית: פועלת")
                                      : L("Voice chat: off", "Голосовой чат: выключен", "שיחה קולית: כבויה"),
                                "@voice", new() { { "on", voice ? "0" : "1" } }, null, "ghost"));
            int missing = MinPlayers - seated.Count;
            s.Add(missing <= 0
                ? UiNode.Button(L("BEGIN", "НАЧАТЬ", "התחל"), "@start", null, null, "primary big")
                : new UiNode { Type = "button", Disabled = true, Style = "big",
                               Text = L($"{missing} MORE TO START", $"НУЖНО ЕЩЁ: {missing}", $"חסרים עוד {missing}") });
            return s;
        }

        // Five missions: done ones show their result, the others the team size they need.
        private UiNode MissionTrack(int n)
        {
            var results = Results;
            var pills = new List<UiNode>();
            for (int m = 1; m <= 5; m++)
            {
                string label = TeamSize(n, m).ToString(); string style = "pill";
                if (m <= results.Count) { label = results[m - 1] == "S" ? "✔" : "✖"; style += results[m - 1] == "S" ? " ok" : " no"; }
                else if (m == MissionNum && !GameData.Attributes.ContainsKey("over")) style += " cur";
                pills.Add(UiNode.Text_(label, null, null, style));
            }
            return UiNode.Row(pills.ToArray());
        }

        private UiNode TeamRow()
            => UiNode.Row(Team.Select(x => UiNode.Text_(Name(x), null, null, "chip cur")).ToArray());

        // What has happened so far, newest first.
        private UiNode? History(string lang)
        {
            string L(string en, string ru, string he) => T(lang, en, ru, he);
            var recs = Attr("hist").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (recs.Length == 0) return null;

            var blocks = new List<List<UiNode>>();
            foreach (var rec in recs)
            {
                var f = rec.Split('|');
                if (f[0] == "P")
                {
                    bool ok = f[4] == "1";
                    var team = string.Join(", ", f[3].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Name));
                    var head = UiNode.Row(
                        UiNode.Text_("M" + f[1], null, null, "chip"),
                        UiNode.Text_($"{Name(f[2])} → {team}"),
                        UiNode.Text_((ok ? L("APPROVED", "ОДОБРЕНО", "אושר") : L("REJECTED", "ОТКЛОНЕНО", "נדחה")) + $" {f[5]}–{f[6]}", null, null, ok ? "chip ok" : "chip no"));
                    var votes = f[7].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v =>
                    {
                        var kv = v.Split(':'); bool ap = kv[1] == "1";
                        return UiNode.Text_((ap ? "✔ " : "✖ ") + Name(kv[0]), null, null, ap ? "chip ok" : "chip no");
                    }).ToArray();
                    blocks.Add(new() { head, UiNode.Row(votes) });
                }
                else if (f[0] == "M")
                {
                    bool success = f[2] == "1";
                    blocks.Add(new() { UiNode.Row(
                        UiNode.Text_("M" + f[1], null, null, "chip"),
                        UiNode.Text_(success
                            ? L("Mission succeeded", "Миссия выполнена", "המשימה הצליחה")
                            : L($"Mission sabotaged · sabotage cards: {f[3]}", $"Миссия сорвана · карт саботажа: {f[3]}", $"המשימה חובלה · קלפי חבלה: {f[3]}"),
                            success ? "5fd882" : "ff8a80")) });
                }
            }
            blocks.Reverse();

            var kids = new List<UiNode>();
            foreach (var bl in blocks) kids.AddRange(bl);
            return UiNode.Col(kids.ToArray());
        }
    }
}
