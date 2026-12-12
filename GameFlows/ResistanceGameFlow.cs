
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using MG.Server.Controllers;
using MG.Server.Database;
using MG.Server.Entities;
using MG.Server.Services;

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
        protected const int MAXSEATS = 10;
        public override int MinPlayers => 5;

        // ===================== SECRECY =====================
        // Each viewer gets their own copy of the game with the other seats' secrets removed
        // (BaseGameFlow.RedactFor), and a screen that says only what that seat may know.
        public override bool HasHiddenInfo => true;

        /// <summary>Per-seat secrets: your own role is yours to see; nobody else's is.</summary>
        protected static readonly string[] SeatSecrets =
        {
            "role:",   // "spy" | "resistance"
            "mcard:",  // mission success/sabotage card; only the FAIL COUNT is ever public
        };

        protected virtual string[] SeatSecretKeys => SeatSecrets;

        public override void RedactFor(GameData view, string? userId)
        {
            // Game over: everything is public. The end screen shows every role.
            if (view.GameStatus == GameStatusEnum.ENDED
                || view.Attributes?.GetValueOrDefault("over") == "1") return;

            var mine = SeatIdsOf(view, userId);
            RedactOtherSeatKeys(view, SeatSecretKeys, mine);
            // The votes on a team are opened together: while the table is still voting, nobody
            // sees how anyone else voted. After that they are public.
            if (view.Attributes?.GetValueOrDefault("phase") == "vote")
                RedactOtherSeatKeys(view, new[] { "vote:" }, mine);
        }

        public ResistanceGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.RESISTANCE;
        }

        protected static string Arg(ExecuteActionData d, string key)
            => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";

        // ============================ rules tables ============================
        // Spies by total player count (5..10): 2,2,3,3,3,4.
        protected static int SpyCount(int n) => n switch { 5 => 2, 6 => 2, 7 => 3, 8 => 3, 9 => 3, 10 => 4, _ => Math.Max(1, n / 3) };

        // Team size per mission (1..5), indexed by player count. Rows from the rulebook table.
        protected static readonly Dictionary<int, int[]> TEAM = new()
        {
            { 5,  new[] { 2, 3, 2, 3, 3 } },
            { 6,  new[] { 2, 3, 4, 3, 4 } },
            { 7,  new[] { 2, 3, 3, 4, 4 } },
            { 8,  new[] { 3, 4, 4, 5, 5 } },
            { 9,  new[] { 3, 4, 4, 5, 5 } },
            { 10, new[] { 3, 4, 4, 5, 5 } },
        };
        protected static int TeamSize(int n, int mission)
        {
            var row = TEAM.TryGetValue(n, out var r) ? r : TEAM[Math.Clamp(n, 5, 10)];
            return row[Math.Clamp(mission, 1, 5) - 1];
        }
        // Mission 4 in games of 7+ needs TWO sabotages to fail.
        /// <summary>How many players the mission takes in this game.</summary>
        protected virtual int TeamNeed(int mission) => TeamSize(Occupied().Count, mission);
        /// <summary>Whatever else the leader must settle before the team goes to the vote is settled.</summary>
        protected virtual bool TeamReady() => true;
        protected static int FailsNeeded(int n, int mission) => (mission == 4 && n >= 7) ? 2 : 1;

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
            AfterRolesDealt(seats, rnd);
            return Task.CompletedTask;
        }

        /// <summary>For a game built on this one: deal its own characters on top of the two sides.</summary>
        protected virtual void AfterRolesDealt(List<string> seats, Random rnd) { }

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
        [GameAction] public async Task Mission(ExecuteActionData d)      { DoMission(d.Player!.Id, Arg(d, "card")); await Task.CompletedTask; }

        // ============================ AI ============================
        // A bot decides three things: the team it proposes as leader, its vote, and (a spy on a
        // mission) its card. With a language model switched on (Services/Llm.cs) the model
        // decides, knowing exactly what that seat knows and nothing more; without one, or when
        // it is late or answers nonsense, the built-in rules below decide. Bots do not talk.
        public override bool IsAITurn(PlayerData player)
        {
            if (GameData.Attributes.ContainsKey("over")) return false;
            var id = player.Id;
            switch (Phase)
            {
                case "reveal":  return GameData.Attributes.GetValueOrDefault("ack:" + id) != "1";
                case "team":    return id == Leader;
                case "vote":    return IsOccupied(id) && !GameData.Attributes.ContainsKey("vote:" + id) && MayVote(id);
                case "mission": return Team.Contains(id) && !GameData.Attributes.ContainsKey("mcard:" + id);
                default:        return false;
            }
        }

        /// <summary>What a bot thought, and the moment of the game it thought it about.</summary>
        protected sealed record Thought(string moment, JsonElement? answer);

        // The moment a decision belongs to. If the game has moved on while the bot was thinking,
        // the thought is dropped.
        protected string Moment() => $"{Phase}|{MissionNum}|{VoteTrack}|{Leader}|{Attr("team")}|{Attr("hist").Length}";

        protected override Func<Task<object?>>? PrepareAI(PlayerData player)
        {
            if (!IsAITurn(player) || Phase == "reveal") return null;   // looking at one's role takes no thought
            var id = player.Id;
            string phase = Phase, moment = Moment();

            // The question, if this is a decision the model makes. A loyal player on a mission
            // has no choice to make.
            string? question = null; object? schema = null;
            var letters = Occupied().Select(Letter).ToArray();
            if (Llm.On && phase == "team")
            {
                int size = TeamNeed(MissionNum);
                question = $"You are the leader of mission {MissionNum}. Choose exactly {size} players for the team (you may include yourself). "
                         + "Answer as JSON: {\"why\": one short sentence, \"team\": the letters of the players you choose}.";
                schema = Schema("team", new { type = "array", items = new { type = "string", @enum = letters } });
            }
            else if (Llm.On && phase == "vote")
            {
                question = $"Leader {Letter(Leader)} proposes this team for mission {MissionNum}: {string.Join(", ", Team.Select(Letter))}. Vote on it. "
                         + "Answer as JSON: {\"why\": one short sentence, \"vote\": \"approve\" or \"reject\"}.";
                schema = Schema("vote", new { type = "string", @enum = new[] { "approve", "reject" } });
            }
            else if (Llm.On && phase == "mission" && Cards(id).Count > 1)
            {
                var res = Results;
                var options = Cards(id).Select(c => c == "fail" ? "sabotage" : c).ToArray();   // "sabotage" is the model's word for the fail card
                question = $"You are on the team of mission {MissionNum}: {string.Join(", ", Team.Select(Letter))}. Play your card in secret. "
                         + $"If this mission succeeds the Resistance has {res.Count(r => r == "S") + 1} of the 3 it needs; if it fails the spies have {res.Count(r => r == "F") + 1} of 3"
                         + (FailsNeeded(Occupied().Count, MissionNum) == 2 ? " (this mission fails only with two sabotage cards). " : ". ")
                         + "Answer as JSON: {\"why\": one short sentence, \"card\": " + string.Join(" or ", options.Select(o => "\"" + o + "\"")) + "}.";
                schema = Schema("card", new { type = "string", @enum = options });
            }
            string brief = question == null ? "" : Brief(id) + "\n\n" + question;
            int pause = Random.Shared.Next(900, 2600);   // nobody at a table answers in no time

            return async () =>
            {
                var clock = Stopwatch.StartNew();
                JsonElement? answer = question == null ? null : await Llm.Ask(AiTask + "." + phase, AiRules, brief, schema!);
                if (clock.ElapsedMilliseconds < pause) await Task.Delay(pause - (int)clock.ElapsedMilliseconds);
                return new Thought(moment, answer);
            };
        }

        protected override async Task<bool> PlayAI(PlayerData player, Random rnd, object? thought)
        {
            await Task.CompletedTask;
            if (!IsAITurn(player)) return false;
            var id = player.Id;
            JsonElement? answer = thought is Thought t && t.moment == Moment() ? t.answer : null;
            switch (Phase)
            {
                case "reveal":
                    DoAck(id);
                    break;
                case "team":
                    GameData.Attributes["team"] = string.Join(",", TeamFrom(answer) ?? AiPickTeam(id, rnd));
                    AiEquipTeam(id, rnd);
                    DoPropose(id);
                    break;
                case "vote":
                    DoVote(id, Word(answer, "vote") switch { "approve" => true, "reject" => false, _ => AiVoteApprove(id, rnd) });
                    break;
                case "mission":
                    DoMission(id, Word(answer, "card") switch { "sabotage" => "fail", { } named => named, _ => AiCard(id, rnd) });
                    break;
            }
            return true;
        }

        /// <summary>The card a bot plays by the built-in rules.</summary>
        protected virtual string AiCard(string id, Random rnd) => AiSabotage(id, rnd) ? "fail" : "success";
        /// <summary>What a bot leader settles besides the team itself, before the vote. Nothing here.</summary>
        protected virtual void AiEquipTeam(string leaderId, Random rnd) { }

        // ---- what the model is told ----
        protected virtual string AiTask => "resistance";
        protected virtual string AiRules => Rules;
        protected const string Rules =
            "You are one of the players in a game of The Resistance, a hidden-role board game. You play to win for your own side.\n"
          + "The game: some players are secretly spies, the rest are loyal to the Resistance. Spies know each other; a loyal player knows only their own role.\n"
          + "There are up to five missions. Each round the leader proposes a team of the required size, then everyone votes on it at once: "
          + "a strict majority approves it, otherwise the lead passes to the next player. Five rejected teams in a row and the spies win.\n"
          + "An approved team plays cards in secret: a loyal player always plays success, a spy chooses success or sabotage. "
          + "One sabotage fails the mission (where stated, two are needed). Three successful missions: the Resistance wins. Three failed: the spies win.\n"
          + "Play like a strong human player. If you are loyal: work out who the spies are from the public record - who was on failed missions, "
          + "who proposed and who approved those teams - and keep them off missions; a team that needs a fifth vote in a row must not be rejected. "
          + "If you are a spy: you win only by failing three missions, so staying hidden is worth nothing once the Resistance wins. "
          + "Propose and vote as a loyal player plausibly would and get a spy onto every mission you can. On a mission, sabotage unless there is a clear reason not to: "
          + "another spy on the same team who will (two sabotage cards on one mission give both away), or a first mission where you would be the only suspect. "
          + "When the Resistance already has two missions you must sabotage, or the game is lost.\n"
          + "Answer with JSON only.";

        protected static object Schema(string field, object type) => new
        {
            type = "object",
            properties = new Dictionary<string, object> { { "why", new { type = "string" } }, { field, type } },
            required = new[] { "why", field },
            additionalProperties = false,
        };

        // Players are named to the model by a letter, in seating order: names can repeat or be odd.
        protected string Letter(string id) => ((char)('A' + Math.Max(0, Occupied().IndexOf(id)))).ToString();

        /// <summary>What this seat was told in secret, in one line for the model.</summary>
        protected virtual string RoleBrief(string id)
        {
            var occ = Occupied();
            return IsSpy(id)
                ? $"You are {Letter(id)}. Your secret role: SPY. The spies are: {string.Join(", ", occ.Where(IsSpy).Select(Letter))}. Everyone else is loyal."
                : $"You are {Letter(id)}. Your secret role: LOYAL. {SpyCount(occ.Count)} of the other players are spies; you do not know which.";
        }

        /// <summary>Everything this seat knows: its role, and the public record of the game so far.</summary>
        protected virtual string Brief(string id)
        {
            var occ = Occupied();
            int n = occ.Count;
            var s = new StringBuilder();
            s.AppendLine("Players, in seating order (the lead passes in this order): "
                + string.Join(", ", occ.Select(x => Letter(x) + " " + Name(x) + (x == id ? " (you)" : ""))) + ".");
            s.AppendLine(RoleBrief(id));
            s.AppendLine("Team size for missions 1 to 5: " + string.Join(", ", Enumerable.Range(1, 5).Select(m => TeamNeed(m)))
                + (FailsNeeded(n, 4) == 2 ? ". Mission 4 fails only with two sabotages." : "."));

            var results = Results;
            s.AppendLine($"Score: {results.Count(r => r == "S")} missions succeeded (the Resistance wins at 3), {results.Count(r => r == "F")} failed (the spies win at 3).");
            var record = Attr("hist").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (record.Length > 0) s.AppendLine("The record so far:");
            foreach (var rec in record)
            {
                var f = rec.Split('|');
                if (f[0] == "P")
                {
                    var votes = f[7].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => v.Split(':')).ToList();
                    s.AppendLine($"- Mission {f[1]}: leader {Letter(f[2])} proposed {string.Join(", ", f[3].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Letter))}"
                        + $" - {(f[4] == "1" ? "approved" : "rejected")} {f[5]}-{f[6]}"
                        + $" (approve: {string.Join(", ", votes.Where(v => v[1] == "1").Select(v => Letter(v[0])))};"
                        + $" reject: {string.Join(", ", votes.Where(v => v[1] == "0").Select(v => Letter(v[0])))}).");
                }
                else if (f[0] == "M")
                    s.AppendLine($"- Mission {f[1]} outcome: {(f[2] == "1" ? "SUCCESS" : "FAILED")}, sabotage cards played: {f[3]}.");
            }
            s.Append($"Now: mission {MissionNum}. Teams rejected in a row in this round: {VoteTrack} of 5.");
            return s.ToString();
        }

        // ---- reading the model's answer; anything unusable is null and the rules decide ----
        protected static string? Word(JsonElement? answer, string field)
            => answer is JsonElement a && a.ValueKind == JsonValueKind.Object
               && a.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        protected List<string>? TeamFrom(JsonElement? answer)
        {
            if (answer is not JsonElement a || a.ValueKind != JsonValueKind.Object
                || !a.TryGetProperty("team", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            var occ = Occupied();
            var team = list.EnumerateArray()
                .Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "")
                .Select(l => l.Length == 1 ? l[0] - 'A' : -1)
                .Where(i => i >= 0 && i < occ.Count).Select(i => occ[i]).Distinct().ToList();
            return team.Count == TeamNeed(MissionNum) ? team : null;
        }

        // ---- the built-in rules: what a bot does without a model ----
        // Leader picks a team of the required size, always including self. A SPY leader fills at
        // random (guaranteeing a spy on the mission). A RESISTANCE leader prefers the least-suspected
        // players (those not seen on a failed mission).
        protected List<string> AiPickTeam(string leaderId, Random rnd)
        {
            int size = TeamNeed(MissionNum);
            var chosen = new List<string> { leaderId };
            IEnumerable<string> pool = Occupied().Where(x => x != leaderId);
            pool = IsSpy(leaderId)
                ? pool.OrderBy(_ => rnd.Next())
                : pool.OrderBy(Susp).ThenBy(_ => rnd.Next());   // trust the clean players
            foreach (var x in pool) { if (chosen.Count >= size) break; chosen.Add(x); }
            return chosen;
        }

        protected bool AiVoteApprove(string id, Random rnd)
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

        protected bool AiSabotage(string id, Random rnd)
        {
            if (!IsSpy(id)) return false;                 // resistance can never sabotage
            double p = MissionNum == 1 ? 0.5 : 0.8;       // vary behaviour a little across rounds
            return rnd.NextDouble() < p;
        }

        // ============================ state mutation / rules ============================
        protected void DoAck(string id)
        {
            if (Phase != "reveal" || !IsOccupied(id)) return;
            GameData.Attributes["ack:" + id] = "1";
            if (Occupied().All(x => GameData.Attributes.GetValueOrDefault("ack:" + x) == "1"))
            {
                GameData.Attributes["phase"] = "team";
                QuestBegins();
            }
        }

        /// <summary>A new mission begins (the first one, or the one after a result): the phase is "team". A game may do something first.</summary>
        protected virtual void QuestBegins() { }
        /// <summary>This seat may cast (or change) its vote now.</summary>
        protected virtual bool MayVote(string id) => true;
        /// <summary>How long the opened vote stays on the screen.</summary>
        protected virtual int VoteResultPause => VoteResultMs;

        // The leader builds the team one player at a time, and the whole table watches it form.
        protected void DoToggleTeam(string leaderId, string seatId)
        {
            if (Phase != "team" || leaderId != Leader || !IsOccupied(seatId)) return;
            var team = Team;
            if (!team.Remove(seatId))
            {
                if (team.Count >= TeamNeed(MissionNum)) return;   // full
                team.Add(seatId);
            }
            GameData.Attributes["team"] = string.Join(",", team);
        }

        protected void DoPropose(string leaderId)
        {
            if (Phase != "team" || leaderId != Leader) return;
            if (Team.Count != TeamNeed(MissionNum) || !TeamReady()) return;   // not complete yet
            foreach (var id in Occupied()) GameData.Attributes.Remove("vote:" + id);
            GameData.Attributes["phase"] = "vote";
        }

        // A vote can be changed until the last one is in; then all of them are shown at once.
        protected void DoVote(string id, bool approve)
        {
            if (Phase != "vote" || !IsOccupied(id) || !MayVote(id)) return;
            GameData.Attributes["vote:" + id] = approve ? "approve" : "reject";

            var occ = Occupied();
            if (!occ.All(x => GameData.Attributes.ContainsKey("vote:" + x))) return;   // still voting

            int approves = occ.Count(x => GameData.Attributes["vote:" + x] == "approve");
            bool approved = approves * 2 > occ.Count;                       // strict majority; tie = reject
            LogVote(approved, approves, occ.Count - approves);
            GameData.Attributes["voteOk"] = approved ? "1" : "0";
            if (!approved) GameData.Attributes["voteTrack"] = (VoteTrack + 1).ToString();
            ShowThen("voteResult", VoteResultPause);
        }

        protected virtual void AfterVoteResult()
        {
            var occ = Occupied();
            if (Attr("voteOk") == "1")
            {
                GameData.Attributes["voteTrack"] = "0";
                foreach (var x in occ) GameData.Attributes.Remove("mcard:" + x);
                GameData.Attributes["phase"] = "mission";
                return;
            }
            if (VoteTrack >= 5) { EndWith("spy", "rejects"); return; }
            GameData.Attributes["leader"] = NextLeader();
            GameData.Attributes["team"] = "";
            foreach (var x in occ) GameData.Attributes.Remove("vote:" + x);
            GameData.Attributes["phase"] = "team";
        }

        /// <summary>The cards a seat may play on the mission. Asked for any other, it plays the first.</summary>
        protected virtual List<string> Cards(string id) => IsSpy(id) ? new() { "success", "fail" } : new() { "success" };

        protected void DoMission(string id, string card)
        {
            if (Phase != "mission" || !Team.Contains(id)) return;
            if (GameData.Attributes.ContainsKey("mcard:" + id)) return;
            var may = Cards(id);
            GameData.Attributes["mcard:" + id] = may.Contains(card) ? card : may[0];
            if (Team.All(x => GameData.Attributes.ContainsKey("mcard:" + x))) CardsAreIn();
        }

        /// <summary>Every member of the team has played. Here the cards are turned over; a game may do something with them first.</summary>
        protected virtual void CardsAreIn() => Resolve();

        /// <summary>The cards that count, and what they add up to.</summary>
        protected virtual List<string> PlayedCards() => Team.Select(x => Attr("mcard:" + x)).ToList();
        protected virtual (bool success, int fails) Outcome(List<string> cards)
        {
            int fails = cards.Count(c => c == "fail");
            return (fails < FailsNeeded(Occupied().Count, MissionNum), fails);
        }

        protected void Resolve()
        {
            var cards = PlayedCards();
            var (success, fails) = Outcome(cards);
            var results = Results;
            results.Add(success ? "S" : "F");
            GameData.Attributes["results"] = string.Join(",", results);
            // Public suspicion: everyone on a failed mission gets a mark (drives the resistance AI).
            if (!success)
                foreach (var x in Team)
                    GameData.Attributes["susp:" + x] = (Susp(x) + 1).ToString();
            // The cards go into the record sorted: their order must not say who played which.
            AppendHist($"M|{MissionNum}|{(success ? 1 : 0)}|{fails}|{string.Join(",", cards.OrderBy(c => c))}");
            ShowThen("missionResult", MissionResultMs);
        }

        protected virtual void AfterMissionResult()
        {
            var results = Results;
            if (results.Count(r => r == "S") >= 3) { EndWith("resistance", "missions"); return; }
            if (results.Count(r => r == "F") >= 3) { EndWith("spy", "missions"); return; }

            // Next round.
            GameData.Attributes["mnum"] = (MissionNum + 1).ToString();
            GameData.Attributes["voteTrack"] = "0";
            GameData.Attributes["leader"] = NextLeader();
            ClearRoundState();
            GameData.Attributes["phase"] = "team";
            QuestBegins();
        }

        // A result is a phase of its own: everyone looks at it for a few seconds, then the game
        // moves on by itself. The stamp ties the timer to this one showing of the phase.
        protected const int VoteResultMs = 4500, MissionResultMs = 5500;
        protected void ShowThen(string phase, int ms)
        {
            var stamp = Guid.NewGuid().ToString("N");
            GameData.Attributes["phase"] = phase;
            GameData.Attributes["stamp"] = stamp;
            Later(ms, () =>
            {
                if (Phase != phase || Attr("stamp") != stamp) return false;
                if (phase == "voteResult") AfterVoteResult(); else AfterMissionResult();
                return true;
            });
        }

        // A game loaded from the store in the middle of a result has lost its timer.
        public override void Resume()
        {
            if (Phase == "voteResult" || Phase == "missionResult") ShowThen(Phase, 1500);
        }

        // winnerRole: "spy" | "resistance".  reason: "missions" (three of them) | "rejects" (five teams).
        protected virtual void EndWith(string winnerRole, string reason)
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

        protected void ClearRoundState()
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
        //   M|mission|success(1/0)|sabotages|the cards that counted (csv, sorted)
        protected void LogVote(bool approved, int approves, int rejects)
        {
            var votes = string.Join(",", Occupied().Select(x =>
                x + ":" + (GameData.Attributes["vote:" + x] == "approve" ? "1" : "0")));
            AppendHist($"P|{MissionNum}|{Leader}|{string.Join(",", Team)}|{(approved ? 1 : 0)}|{approves}|{rejects}|{votes}");
        }

        protected void AppendHist(string rec)
        {
            var cur = GameData.Attributes.GetValueOrDefault("hist", "");
            GameData.Attributes["hist"] = string.IsNullOrEmpty(cur) ? rec : cur + "\n" + rec;
        }

        // ============================ helpers ============================
        protected string Attr(string k) => GameData.Attributes.GetValueOrDefault(k, "");
        protected string Phase => GameData.Attributes.GetValueOrDefault("phase", "reveal");
        protected string Leader => Attr("leader");
        protected int MissionNum => int.TryParse(Attr("mnum"), out var v) ? v : 1;
        protected int VoteTrack => int.TryParse(Attr("voteTrack"), out var v) ? v : 0;
        protected List<string> Team => Attr("team").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        protected List<string> Results => Attr("results").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

        protected string Role(string id) => GameData.Attributes.GetValueOrDefault("role:" + id, "resistance");
        protected bool IsSpy(string id) => Role(id) == "spy";
        // How many failed missions this player has been seen on (public info, used by the AI).
        protected int Susp(string id) => int.TryParse(Attr("susp:" + id), out var v) ? v : 0;

        protected List<string> Occupied()
        {
            // Stable seating order once the game has started.
            var stored = Attr("order");
            if (!string.IsNullOrEmpty(stored))
                return stored.Split(',', StringSplitOptions.RemoveEmptyEntries)
                             .Where(id => GameData.Players.Any(p => p.Id == id && p.Type != PlayerTypeEnum.EMPTY_SEAT))
                             .ToList();
            return GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList();
        }

        protected bool IsOccupied(string id) => Occupied().Contains(id);

        protected string NextLeader()
        {
            var occ = Occupied();
            if (occ.Count == 0) return "";
            int i = occ.IndexOf(Leader);
            return occ[(i < 0 ? 0 : i + 1) % occ.Count];
        }

        protected string Name(string id)
        {
            var p = GameData.Players.Find(x => x.Id == id);
            return p != null ? PlayerDisplayName(p) : "?";
        }

        protected int VoteCount() => Occupied().Count(x => GameData.Attributes.ContainsKey("vote:" + x));
        protected int MissionCount() => Team.Count(x => GameData.Attributes.ContainsKey("mcard:" + x));

        // =====================================================================================
        // THE SCREEN. Everything one viewer sees, in their language: every text, every button and
        // where it sits. The classes are the ones in GameContent/games/resistance/ui.css.
        // =====================================================================================
        public override string? Css => "resistance/ui.css";

        public override List<UiNode>? Screen2D(string? userId, string lang) => NewUi(userId, lang).Build();
        protected virtual Ui NewUi(string? userId, string lang) => new Ui(this, userId, lang);

        protected bool IsBot(string id) => GameData.Players.Find(p => p.Id == id)?.Type == PlayerTypeEnum.AI;

        /// <summary>One viewer's screen. `me` is the viewer's seat in the game, or null for a spectator.</summary>
        protected class Ui
        {
            protected readonly ResistanceGameFlow g;
            protected readonly string? userId;
            protected readonly string lang;
            protected readonly List<string> occ;
            protected readonly int n;
            protected readonly string? me;
            protected readonly bool host;
            protected readonly bool started;

            public Ui(ResistanceGameFlow flow, string? userId, string lang)
            {
                g = flow; this.userId = userId; this.lang = lang;
                occ = g.Occupied(); n = occ.Count;
                host = userId != null && userId == g.GameData.CreatorId;
                started = g.GameData.GameStatus == GameStatusEnum.PLAY || g.GameData.GameStatus == GameStatusEnum.ENDED;
                var seat = userId == null ? null
                    : g.GameData.Players.FirstOrDefault(p => p.Type == PlayerTypeEnum.HUMAN && p.User?.Id == userId)?.Id;
                me = seat != null && occ.Contains(seat) ? seat : null;
            }

            // ---- small builders ----
            protected string L(string en, string ru, string he) => T(lang, en, ru, he);

            // The texts that belong to the game's story rather than to its rules. A game built on
            // this one (Avalon) tells the same rules in its own words.
            protected virtual string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Assemble the cell", "Соберите ячейку", "אספו את התא"),
                "tapHint"    => L("Tap a finished mission to review the team & vote", "Нажмите на завершённую миссию, чтобы увидеть команду и голоса", "הקש על משימה שהסתיימה כדי לראות את הצוות וההצבעה"),
                "tapHint2"   => L("Tap a mission to review the team & vote", "Нажмите на миссию, чтобы увидеть команду и голоса", "הקש על משימה כדי לראות את הצוות וההצבעה"),
                "missions"   => L("Missions", "Миссии", "משימות"),
                "goesOn"     => L("The team goes on the mission.", "Команда отправляется на миссию.", "הצוות יוצא למשימה."),
                "onMission"  => L("You are on the mission", "Вы на миссии", "אתה במשימה"),
                "cardHelp"   => L("Only spies can choose Sabotage. Your choice stays secret.", "Саботаж могут выбрать только шпионы. Ваш выбор останется в тайне.", "רק מרגלים יכולים לבחור חבלה. הבחירה שלך נשארת סודית."),
                "success"    => L("Success", "Успех", "הצלחה"),
                "sabotage"   => L("Sabotage", "Саботаж", "חבלה"),
                "offTitle"   => L("This one is without you", "Эта миссия без вас", "הפעם צופים מהצד"),
                "offText"    => L("You are not on this mission. The team secretly plays cards to decide its outcome.", "Вы не участвуете в этой миссии. Команда тайно разыгрывает карты и решает её исход.", "לא נבחרת למשימה הזו. חברי הצוות משחקים קלפים בסתר וקובעים את התוצאה."),
                "outcomeOk"  => L("Success", "Миссия выполнена", "הצליחה"),
                "outcomeBad" => L("Sabotaged", "Миссия сорвана", "סוכלה"),
                "waitRoles"  => L("Waiting for all agents to confirm their roles.", "Ждём, пока все агенты подтвердят роли.", "ממתינים שכל הסוכנים יאשרו את התפקיד."),
                "begin"      => L("Begin briefing", "Начать брифинг", "התחל תדריך"),
                "eyesOnly"   => L("Eyes only · agent {0}", "Только для вас · агент {0}", "לעיניך בלבד · סוכן {0}"),
                "classified" => L("Your allegiance is classified", "Ваша сторона засекречена", "הצד שלך מסווג"),
                "trackLetter" => "M",
                _ => key,
            };
            protected virtual string MissionName(int m) => L($"Mission {m}", $"Миссия {m}", $"משימה {m}");
            protected virtual string RootClass => "rs";
            /// <summary>The waiting room's own controls for the host (a game's options). None here.</summary>
            protected virtual UiNode? LobbyOptions() => null;
            /// <summary>A screen for a phase this game does not have. Null: not mine.</summary>
            protected virtual List<UiNode?>? PhaseScreen(string phase) => null;
            /// <summary>A class on a player's tile for something the whole table knows about that player.</summary>
            protected virtual string TileClass(string id) => "";
            /// <summary>The leader's controls for what a team needs besides its members (who carries what). None here.</summary>
            protected virtual UiNode? TeamExtras() => null;
            /// <summary>What the leader still has to settle when the team is full but not ready.</summary>
            protected virtual string TeamBlocker() => "";
            /// <summary>Why the game cannot start yet although enough players sit (shown on the start button). Null: it can.</summary>
            protected virtual string? StartBlocker(int players) => null;
            /// <summary>The player has opened their role, and the game is on: from then on it stays one tap away.</summary>
            protected bool RoleSeen => me != null && started && !g.GameData.Attributes.ContainsKey("over")
                                       && !(g.Phase == "reveal" && g.Attr("ack:" + me) != "1");
            protected static UiNode B(string cls, string? text = null, params UiNode?[] kids)
            {
                var b = UiNode.Box(cls, kids);
                b.Text = text;
                return b;
            }
            protected static UiNode Ic(string name, string cls = "") => UiNode.Box(("ic ic-" + name + " " + cls).Trim());
            protected static UiNode Label(string text) => UiNode.T("rs-label", text);
            protected static UiNode Rule(string text) => B("rs-rule", null, Label(text));
            protected static UiNode Btn(string cls, string text, string? action, Dictionary<string, string>? args = null, bool disabled = false)
                => new UiNode { Type = "button", Class = cls, Text = text, Action = action, Args = args, Disabled = disabled };
            protected static UiNode Mark(bool yes) => B("rs-b mark " + (yes ? "yes" : "no"), null, Ic(yes ? "check" : "x"));
            protected static string Pct(double v) => v.ToString("0.#", CultureInfo.InvariantCulture) + "%";

            protected static string Initials(string name)
            {
                var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) return "?";
                var s = parts.Length == 1 ? parts[0].Substring(0, Math.Min(2, parts[0].Length))
                                          : parts[0].Substring(0, 1) + parts[1].Substring(0, 1);
                return s.ToUpperInvariant();
            }

            // The tile that stands for a player: initials on that seat's own colour.
            protected virtual UiNode Av(string id, bool crown = false, UiNode? mark = null)
            {
                int i = Math.Max(0, occ.IndexOf(id));
                var av = B("rs-av", Initials(g.Name(id))).Var("h", ((i * 360 / Math.Max(1, n)) + 24).ToString());
                if (crown) av.Add(B("rs-b crown", null, Ic("crown")));
                if (g.IsBot(id)) av.Add(B("rs-b bot", null, Ic("bot")));
                if (mark != null) av.Add(mark);
                return av;
            }

            protected UiNode Player(string id, string cls = "", bool crown = false, UiNode? mark = null, string? action = null)
            {
                var p = action == null ? B("rs-pl") : Btn("rs-pl", "", action, new() { { "seat", id } });
                p.Text = null;
                p.Class = string.Join(" ", new[] { "rs-pl", id == me ? "me" : "", TileClass(id), cls }.Where(x => x != ""));
                return p.Add(Av(id, crown, mark), UiNode.T("rs-pl-n", g.Name(id)));
            }

            // ---- the whole screen ----
            public List<UiNode> Build()
            {
                string tint = "";
                List<UiNode?> body;
                if (!started) body = WaitingRoom();
                else if (g.GameData.Attributes.ContainsKey("over")) { body = Over(); tint = g.Attr("winnerRole") == "spy" ? " spy-tint" : " res-tint"; }
                else if (PhaseScreen(g.Phase) is { } own) body = own;
                else switch (g.Phase)
                {
                    case "reveal":
                        body = me != null && g.Attr("ack:" + me) != "1"
                            ? Secret()
                            : Table(Tx("waitRoles"));
                        break;
                    case "vote": body = Vote(); break;
                    case "voteResult": body = VoteResult(); break;
                    case "mission": body = Mission(); break;
                    case "missionResult": body = MissionResult(); tint = g.Attr("results").EndsWith("S") ? " res-tint" : " spy-tint"; break;
                    default: body = Table(null); break;
                }

                body.Add(Voice());   // the voice controls: at the bottom of every screen
                var frame = B("rs-frame" + tint, null, body.ToArray());
                if (started)
                    for (int m = 1; m <= g.Results.Count; m++) frame.Add(MissionRecord(m));
                frame.Add(Rules());
                if (RoleSeen)   // the player's own role again: a sheet only they can open, and it opens locked, like at the start
                    frame.Add(B("rs-pop", null, B("rs-sheet rs-mine", null, Close("mine"),
                        B("rs-secret", null, Locked("mine.role"), B("rs-center rs-role", null, RoleFacts().ToArray())).SetId("mine.role"))).SetId("mine"));
                return new List<UiNode> { B(RootClass, null, frame) };
            }

            // ---- parts every table screen shares ----
            protected virtual UiNode Top(bool score = true)
            {
                int spies = SpyCount(n);
                var top = B("rs-top");
                if (score)
                    top.Add(B("rs-score", null,
                        Ic("res", "rs-teal"), UiNode.T("rs-num rs-teal", (n - spies).ToString()),
                        UiNode.T("rs-vs", L("vs", "против", "מול")),
                        Ic("spy", "rs-red"), UiNode.T("rs-num rs-red", spies.ToString())));
                if (RoleSeen)
                {
                    var mine = Btn("rs-ibtn rs-mybtn", "", null).Toggles("mine");
                    mine.Text = null;
                    top.Add(mine.Add(Ic("id")));
                }
                var info = Btn("rs-ibtn", "", null).Toggles("info");
                info.Text = null;
                return top.Add(info.Add(Ic("info")));
            }

            // Five missions: done ones show who won them (tap one for its record), the others the
            // team size they need.
            protected virtual UiNode Track()
            {
                var results = g.Results;
                var track = B("rs-track");
                for (int m = 1; m <= 5; m++)
                {
                    bool done = m <= results.Count, ok = done && results[m - 1] == "S";
                    string cls = "rs-m" + (done ? (ok ? " ok" : " bad") : m == g.MissionNum ? " cur" : "");
                    var circle = done ? B("rs-m-c", null, Ic(ok ? "res" : "spy")) : B("rs-m-c rs-num", g.TeamNeed(m).ToString());
                    var node = B(cls, null, circle, UiNode.T("rs-m-l", Tx("trackLetter") + m + (FailsNeeded(n, m) == 2 ? " ×2" : "")));
                    if (done) node.Toggles("m" + m);
                    track.Add(node);
                }
                return track;
            }

            protected virtual List<UiNode?> Header()
            {
                int vt = g.VoteTrack;
                var dots = B("rs-dots");
                for (int i = 0; i < 5; i++)
                    dots.Add(B("rs-dot" + (i < vt ? " used" : i == vt ? " cur" : "") + (i == 4 ? " last" : "")));
                return new List<UiNode?>
                {
                    Top(), Track(),
                    g.Results.Count > 0 ? UiNode.T("rs-hint", Tx("tapHint")) : null,
                    B("rs-meta", null, Label(MissionName(g.MissionNum)), dots),
                };
            }

            protected UiNode Voice() => B("rs-voice", null, new UiNode { Type = "voice" });

            protected UiNode Chips(IEnumerable<string> ids, Func<string, bool> on)
                => B("rs-chips", null, ids.Select(id => (UiNode?)UiNode.T("rs-chip" + (on(id) ? " on" : ""), g.Name(id))).ToArray());

            // ---- before the game ----
            protected virtual List<UiNode?> WaitingRoom()
            {
                var seated = g.GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).ToList();
                var free = g.GameData.Players.FirstOrDefault(p => p.Type == PlayerTypeEnum.EMPTY_SEAT);
                bool iSit = userId != null && seated.Any(p => p.User?.Id == userId);
                Dictionary<string, string> Seat(PlayerData p) => new() { { "seat", p.Id } };

                var list = B("rs-list");
                for (int i = 0; i < seated.Count; i++)
                {
                    var p = seated[i];
                    bool mine = userId != null && p.User?.Id == userId, bot = p.Type == PlayerTypeEnum.AI;
                    bool isHost = p.User?.Id != null && p.User.Id == g.GameData.CreatorId;
                    var av = B("rs-av", Initials(PlayerDisplayName(p))).Var("h", ((i * 360 / Math.Max(1, seated.Count)) + 24).ToString());
                    var row = B("rs-seat", null, av, UiNode.T("rs-seat-n", PlayerDisplayName(p)),
                        mine ? UiNode.T("rs-tag dim", L("You", "Вы", "אתה")) : null,
                        B("rs-grow"),
                        UiNode.T("rs-tag", isHost ? L("Host", "Ведущий", "מארח") : bot ? L("Bot", "Бот", "בוט") : L("Ready", "Готов", "מוכן")));
                    if ((host && !mine) || (mine && !host))
                    {
                        var x = Btn("rs-x", "", "@leave", Seat(p));
                        x.Text = null;
                        row.Add(x.Add(Ic("close")));
                    }
                    list.Add(row);
                }

                var s = new List<UiNode?>
                {
                    Top(false),
                    Label(L("Waiting room", "Комната ожидания", "חדר המתנה")),
                    UiNode.T("rs-h1", Tx("lobbyTitle")),
                    UiNode.T("rs-p", L($"Players: {seated.Count} · {g.MinPlayers}–{MAXSEATS} to start",
                                       $"Игроков: {seated.Count} · для начала нужно {g.MinPlayers}–{MAXSEATS}",
                                       $"שחקנים: {seated.Count} · צריך {g.MinPlayers} עד {MAXSEATS} כדי להתחיל")),
                    list, LobbyOptions(), B("rs-grow"),
                };

                if (host)
                {
                    bool voice = g.GameData.Attributes.ContainsKey("allowVoice");
                    var mic = Btn("rs-tool" + (voice ? " on" : ""), voice ? L("Voice chat: on", "Голосовой чат: включён", "שיחה קולית: פועלת")
                                                                         : L("Voice chat: off", "Голосовой чат: выключен", "שיחה קולית: כבויה"),
                                  "@voice", new() { { "on", voice ? "0" : "1" } }).Add(Ic("mic"));
                    var bot = free == null ? null : Btn("rs-tool", L("Add a bot", "Добавить бота", "הוסף בוט"), "@ai", Seat(free)).Add(Ic("bot"));
                    s.Add(B("rs-tools", null, mic, bot));
                    int missing = g.MinPlayers - seated.Count;
                    string? wait = missing > 0 ? L($"{missing} more to start", $"Нужно ещё: {missing}", $"חסרים עוד {missing}") : StartBlocker(seated.Count);
                    s.Add(wait == null
                        ? Btn("rs-btn primary", Tx("begin"), "@start")
                        : Btn("rs-btn primary", wait, null, null, true));
                }
                else
                {
                    if (!iSit && free != null && userId != null)
                        s.Add(Btn("rs-btn primary", L("Join", "Присоединиться", "הצטרף"), "@join", Seat(free)));
                    s.Add(B("rs-status", L("Waiting for the host to start.", "Ждём, пока ведущий начнёт.", "ממתינים שהמארח יתחיל.")));
                }
                s.Add(B("rs-row", null, Btn("rs-link", L("Games list", "Список игр", "רשימת המשחקים"), "@back")));
                return s;
            }

            // ---- the secret role: closed until the player opens it ----
            protected virtual List<UiNode?> Secret()
                => new List<UiNode?> { Top(false), B("rs-secret", null, Locked("role"), RoleCard()).SetId("role") };

            /// <summary>The closed side of the role: a warning, and the button that opens the node with that id.</summary>
            protected UiNode Locked(string opens)
                => B("rs-center rs-locked", null,
                    Label(string.Format(Tx("eyesOnly"), g.Name(me!))),
                    Ic("lock", "rs-lock"),
                    UiNode.T("rs-h1", Tx("classified")),
                    UiNode.T("rs-p", L("Make sure no one is watching your screen. Reveal your role when you're ready.",
                                       "Убедитесь, что никто не смотрит на ваш экран. Откройте роль, когда будете готовы.",
                                       "ודא שאף אחד לא מסתכל על המסך שלך. חשוף את התפקיד כשתהיה מוכן.")),
                    Btn("rs-btn primary narrow", L("Reveal role", "Открыть роль", "חשוף תפקיד"), null).Toggles(opens));

            // Everyone around the middle, the viewer at the bottom.
            protected UiNode Ring(Func<string, UiNode> tile, UiNode core)
            {
                int k = me != null ? occ.IndexOf(me) : 0;
                var ring = B("rs-ring n" + n);
                for (int i = 0; i < n; i++)
                {
                    double a = (180 + (i - k) * 360.0 / n) * Math.PI / 180;
                    ring.Add(tile(occ[i]).Var("x", Pct(50 + 40 * Math.Sin(a))).Var("y", Pct(50 - 39 * Math.Cos(a))));
                }
                return ring.Add(core);
            }

            /// <summary>What the player sees after opening the role: who they are, and the button that says "seen".</summary>
            protected virtual UiNode RoleCard()
            {
                bool spy = g.IsSpy(me!);
                return B("rs-center rs-role", null, RoleFacts().ToArray())
                    .Add(Btn("rs-btn narrow" + (spy ? " danger" : ""), spy ? L("Close channel", "Закрыть канал", "סגור ערוץ") : L("Ready", "Готов", "מוכן"), nameof(ResistanceGameFlow.Ready)));
            }

            /// <summary>What the player is told in secret: who they are and whom they know. On the role card, and on the "my role" sheet.</summary>
            protected virtual List<UiNode?> RoleFacts()
            {
                bool spy = g.IsSpy(me!);
                string name = g.Name(me!), colour = spy ? "rs-red" : "rs-teal";
                return new List<UiNode?>
                {
                    B("rs-idcard " + colour, null, Ic(spy ? "spy" : "res"), UiNode.T("rs-pl-n", name)),
                    Label(spy ? L("Spy · undercover", "Шпион · под прикрытием", "מרגל · סמוי") : L("Resistance · loyal", "Сопротивление · верный", "המחתרת · נאמן")),
                    UiNode.T("rs-big " + colour, spy ? L("You are a spy", "Вы шпион", "אתה מרגל") : L("You are loyal", "Вы верны", "אתה נאמן")),
                    UiNode.T("rs-p", spy
                        ? L("Blend in. Sabotage missions without being caught. You know your fellow spies.",
                            "Не выдайте себя. Срывайте миссии так, чтобы вас не раскрыли. Вы знаете других шпионов.",
                            "היטמע. חבל במשימות בלי להיתפס. אתה מכיר את שאר המרגלים.")
                        : L("Identify the spies through their votes and missions. Complete 3 missions to win.",
                            "Вычислите шпионов по их голосам и миссиям. Для победы выполните 3 миссии.",
                            "זהה את המרגלים לפי ההצבעות והמשימות שלהם. השלימו 3 משימות כדי לנצח.")),
                    spy ? B("rs-mates", null, occ.Where(x => x != me && g.IsSpy(x)).Select(x => (UiNode?)Player(x)).ToArray()) : null,
                };
            }

            // ---- the table ----
            protected virtual List<UiNode?> Table(string? waiting)
            {
                var team = g.Team;
                int need = g.TeamNeed(g.MissionNum);
                bool leading = waiting == null && me != null && me == g.Leader;

                var ring = Ring(id =>
                {
                    bool on = team.Contains(id), lead = id == g.Leader;
                    return Player(id, (lead ? "leader " : "") + (on ? "on" : ""), lead, on ? Mark(true) : null,
                                  leading ? nameof(ResistanceGameFlow.ToggleTeam) : null);
                }, B("rs-core", null,
                    UiNode.T("rs-h2", L("Team selection", "Выбор команды", "בחירת צוות")),
                    UiNode.T("rs-num", $"{team.Count}/{need}")));

                var s = Header();
                s.Add(ring);
                if (leading)
                    s.Add(TeamExtras());
                if (leading)
                    s.Add(team.Count == need && g.TeamReady()
                        ? Btn("rs-btn primary", L("Send to vote", "На голосование", "שלח להצבעה"), nameof(ResistanceGameFlow.ProposeTeam))
                        : Btn("rs-btn primary", team.Count == need ? TeamBlocker() : L($"Still to select: {need - team.Count}", $"Осталось выбрать: {need - team.Count}", $"נותרו לבחירה: {need - team.Count}"), null, null, true));
                else
                    s.Add(B("rs-status", waiting ?? L($"Waiting for {g.Name(g.Leader)} to propose a team.", $"Ждём, пока {g.Name(g.Leader)} предложит команду.", $"ממתינים ש-{g.Name(g.Leader)} יציע צוות.")));
                return s;
            }

            // ---- the vote on the proposed team ----
            protected virtual List<UiNode?> Vote()
            {
                string leader = g.Name(g.Leader), mine = me == null ? "" : g.Attr("vote:" + me);
                var s = Header();
                s.Add(B("rs-vote", null,
                    Label(L($"Team proposed by {leader}", $"Команду предложил: {leader}", $"הצוות שהציע {leader}")),
                    B("rs-row", null, g.Team.Select(x => (UiNode?)Player(x, "on")).ToArray()),
                    UiNode.T("rs-h2", L("Do you approve this team?", "Вы одобряете эту команду?", "האם לאשר את הצוות?")),
                    Label(L($"Voted {g.VoteCount()}/{n}", $"Проголосовали {g.VoteCount()}/{n}", $"הצביעו {g.VoteCount()}/{n}")),
                    Chips(occ, x => g.GameData.Attributes.ContainsKey("vote:" + x))));
                if (me != null)
                {
                    s.Add(B("rs-pair", null,
                        Tile("yes", "check", L("Approve", "Одобрить", "בעד"), nameof(ResistanceGameFlow.Vote), "vote", "approve", mine == "approve", mine == "reject", !g.MayVote(me)),
                        Tile("no", "x", L("Reject", "Отклонить", "נגד"), nameof(ResistanceGameFlow.Vote), "vote", "reject", mine == "reject", mine == "approve", !g.MayVote(me))));
                    s.Add(UiNode.T("rs-foot-note", mine == ""
                        ? L("Votes are revealed together", "Голоса раскрываются одновременно", "ההצבעות נחשפות יחד")
                        : L("Tap the other card to change your vote. Votes stay hidden until everyone has voted.",
                            "Нажмите на другую карту, чтобы изменить голос. Голоса скрыты, пока не проголосуют все.",
                            "הקש על הקלף השני כדי לשנות את ההצבעה. ההצבעות נסתרות עד שכולם מצביעים.")));
                }
                return s;
            }

            protected static UiNode Tile(string kind, string icon, string text, string action, string key, string value,
                                       bool selected, bool dim, bool disabled = false)
            {
                var t = Btn("rs-tile " + kind + (selected ? " sel" : "") + (dim ? " dim" : ""), text, action, new() { { key, value } }, disabled);
                t.Children = new List<UiNode> { Ic(icon) };
                return t;
            }

            // ---- the vote, opened: shown for a few seconds ----
            protected virtual List<UiNode?> VoteResult()
            {
                bool ok = g.Attr("voteOk") == "1";
                int yes = occ.Count(x => g.Attr("vote:" + x) == "approve");
                string then = ok ? Tx("goesOn")
                    : g.VoteTrack >= 5 ? L("Five teams in a row were rejected.", "Пять команд подряд отклонены.", "חמישה צוותים ברצף נדחו.")
                    : L($"The lead passes to {g.Name(g.NextLeader())}.", $"Лидером становится {g.Name(g.NextLeader())}.", $"ההנהגה עוברת אל {g.Name(g.NextLeader())}.");
                return new List<UiNode?>
                {
                    Top(),
                    B("rs-center rs-pop-in", null,
                        Label(L("Vote result", "Результат голосования", "תוצאת ההצבעה")),
                        UiNode.T("rs-big " + (ok ? "rs-teal" : "rs-red"), ok ? L("Approved", "Одобрено", "אושר") : L("Rejected", "Отклонено", "נדחה")),
                        B("rs-count", null,
                            B("", null, UiNode.T("rs-num rs-teal", yes.ToString()), Label(L("Approve", "За", "בעד"))),
                            B("", null, UiNode.T("rs-num rs-red", (n - yes).ToString()), Label(L("Reject", "Против", "נגד")))),
                        B("rs-voters", null, occ.Select(x => (UiNode?)Player(x, "", false, Mark(g.Attr("vote:" + x) == "approve"))).ToArray()),
                        UiNode.T("rs-p", then)),
                };
            }

            /// <summary>The cards the player may be holding, as tiles; the ones this player cannot play are shut.</summary>
            protected virtual UiNode?[] CardTiles(string played) => new UiNode?[]
            {
                CardTile("yes", "check", Tx("success"), "success", played),
                CardTile("no", "x", Tx("sabotage"), "fail", played),
            };
            protected UiNode CardTile(string kind, string icon, string text, string card, string played)
                => Tile(kind, icon, text, nameof(ResistanceGameFlow.Mission), "card", card, played == card, false, played != "" || !g.Cards(me!).Contains(card));
            /// <summary>One card of a finished mission, turned over.</summary>
            protected virtual UiNode CardMini(string card) => card == "fail" ? B("rs-mini no", null, Ic("x")) : B("rs-mini yes", null, Ic("check"));

            // ---- the mission: the team plays its cards in secret ----
            protected virtual List<UiNode?> Mission()
            {
                var team = g.Team;
                bool onTeam = me != null && team.Contains(me);
                string played = onTeam ? g.Attr("mcard:" + me) : "";
                var progress = new UiNode?[]
                {
                    Label(L($"Played {g.MissionCount()}/{team.Count}", $"Сыграно {g.MissionCount()}/{team.Count}", $"שיחקו {g.MissionCount()}/{team.Count}")),
                    Chips(team, x => g.GameData.Attributes.ContainsKey("mcard:" + x)),
                };

                var s = Header();
                if (!onTeam)
                {
                    s.Add(B("rs-vote", null,
                        Ic("res", "rs-lock"),
                        UiNode.T("rs-h2", Tx("offTitle")),
                        UiNode.T("rs-p", Tx("offText")),
                        B("rs-row", null, team.Select(x => (UiNode?)Player(x, "on")).ToArray())).Add(progress));
                    return s;
                }

                s.Add(B("rs-vote", null,
                    Label(Tx("onMission")),
                    UiNode.T("rs-h1", L("Play your card", "Сыграйте карту", "שחק קלף")),
                    UiNode.T("rs-p", Tx("cardHelp"))).Add(progress));
                s.Add(B("rs-pair cards", null, CardTiles(played)));
                s.Add(UiNode.T("rs-foot-note", played == ""
                    ? L("Cards are shuffled before the reveal", "Карты перемешиваются перед вскрытием", "הקלפים מעורבבים לפני החשיפה")
                    : L("Card played. Waiting for the rest of the team.", "Карта сыграна. Ждём остальных.", "הקלף שוחק. ממתינים לשאר הצוות.")));
                return s;
            }

            protected string OutcomeText(bool success)
                => success ? Tx("outcomeOk") : Tx("outcomeBad");
            protected virtual string CardsLine(int m, MissionRecData rec)
                => L($"Sabotage cards played: {rec.fails}", $"Сыграно карт саботажа: {rec.fails}", $"קלפי חבלה ששוחקו: {rec.fails}");

            // ---- the mission's outcome: shown for a few seconds ----
            protected virtual List<UiNode?> MissionResult()
            {
                var rec = g.MissionRec(g.MissionNum);
                bool success = rec.success;
                var cards = rec.cards.Select(c => (UiNode?)CardMini(c)).ToList();

                string colour = success ? "rs-teal" : "rs-red";
                return new List<UiNode?>
                {
                    Top(),
                    B("rs-center rs-pop-in", null,
                        Label(MissionName(g.MissionNum) + " · " + L("outcome", "итог", "תוצאה")),
                        B("rs-minis", null, cards.ToArray()),
                        Ic(success ? "check" : "x", "rs-seal " + colour),
                        UiNode.T("rs-big " + colour, OutcomeText(success)),
                        UiNode.T("rs-p", CardsLine(g.MissionNum, rec))),
                };
            }

            // ---- the end: who won, and who was who ----
            protected virtual List<UiNode?> Over()
            {
                bool spies = g.Attr("winnerRole") == "spy";
                string colour = spies ? "rs-red" : "rs-teal";
                string reason = !spies ? L("3 missions completed", "Выполнено миссий: 3", "3 משימות הצליחו")
                    : g.Attr("winReason") == "rejects" ? L("5 teams rejected", "Отклонено команд: 5", "5 צוותים נדחו")
                    : L("3 missions sabotaged", "Сорвано миссий: 3", "3 משימות סוכלו");

                var dossier = B("rs-dossier", null, Rule(L("Final dossier", "Итоговое досье", "התיק הסופי")));
                foreach (var id in occ)
                {
                    bool spy = g.IsSpy(id);
                    dossier.Add(B("rs-file", null,
                        Ic(spy ? "spy" : "res", spy ? "rs-red" : "rs-teal"),
                        UiNode.T("rs-seat-n", g.Name(id)),
                        id == me ? UiNode.T("rs-tag dim", L("You", "Вы", "אתה")) : null,
                        UiNode.T("rs-side " + (spy ? "rs-red" : "rs-teal"), spy ? L("Spy", "Шпион", "מרגל") : L("Loyal", "Верный", "נאמן"))));
                }
                var results = g.Results;
                var minis = B("rs-minis");
                for (int m = 1; m <= 5; m++)
                    minis.Add(m > results.Count ? B("rs-mini none", m.ToString())
                        : B("rs-mini " + (results[m - 1] == "S" ? "yes" : "no"), null, Ic(results[m - 1] == "S" ? "check" : "x")).Toggles("m" + m));
                dossier.Add(Rule(Tx("missions")), minis);
                if (results.Count > 0)
                    dossier.Add(UiNode.T("rs-hint", Tx("tapHint2")));

                return new List<UiNode?>
                {
                    Top(false),
                    B("rs-center", null,
                        Ic(spies ? "spy" : "res", "rs-seal " + colour),
                        Label(reason),
                        UiNode.T("rs-big " + colour, spies ? L("Spies win", "Шпионы побеждают", "המרגלים מנצחים") : L("The Resistance wins", "Сопротивление побеждает", "המחתרת מנצחת")),
                        dossier,
                        B("rs-stack", null,
                            host ? Btn("rs-btn primary narrow", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                            Btn("rs-btn narrow", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back"))),
                };
            }

            // ---- sheets over the screen (opened by a Toggle node; the server is not told) ----
            protected UiNode Close(string id)
            {
                var x = Btn("rs-close", "", null).Toggles(id);
                x.Text = null;
                return x.Add(Ic("close"));
            }

            protected UiNode Line(string id, bool crown = false, UiNode? mark = null, UiNode? side = null)
                => B("rs-line", null, Av(id, false, mark), crown ? Ic("crown", "rs-amber") : null, UiNode.T("rs-seat-n", g.Name(id)), side);

            // One finished mission: who led, who went, how everyone voted, and the teams that
            // were turned down first.
            protected virtual UiNode MissionRecord(int m)
            {
                var rec = g.MissionRec(m);
                var sheet = B("rs-sheet", null,
                    Close("m" + m),
                    Label(MissionName(m)),
                    B("rs-h1 " + (rec.success ? "rs-teal" : "rs-red"), null, Ic(rec.success ? "check" : "x"), UiNode.T("", OutcomeText(rec.success))),
                    UiNode.T("rs-p", CardsLine(m, rec)));

                var final = rec.proposals.LastOrDefault(p => p.approved);
                if (final != null)
                {
                    sheet.Add(Rule(L("Leader", "Лидер", "מנהיג")), Line(final.leader, true));
                    sheet.Add(Rule(L("Team", "Команда", "צוות")));
                    foreach (var id in final.team) sheet.Add(Line(id));
                    sheet.Add(Rule(L("The vote", "Голосование", "ההצבעה")));
                    foreach (var v in final.votes)
                        sheet.Add(Line(v.id, false, Mark(v.yes), UiNode.T("rs-side " + (v.yes ? "rs-teal" : "rs-red"),
                            v.yes ? L("Approve", "За", "בעד") : L("Reject", "Против", "נגד"))));
                }
                var earlier = rec.proposals.Where(p => !p.approved).ToList();
                if (earlier.Count > 0)
                {
                    sheet.Add(Rule(L("Earlier proposals this round", "Отклонённые предложения этого раунда", "הצעות קודמות בסבב הזה")));
                    foreach (var p in earlier)
                        sheet.Add(B("rs-old", null,
                            B("rs-line", null, Ic("crown", "rs-amber"), UiNode.T("rs-seat-n", g.Name(p.leader)),
                                B("rs-side rs-red rs-row", null, UiNode.T("", L("Rejected", "Отклонено", "נדחה")), UiNode.T("rs-num", $"{p.yes}–{p.no}"))),
                            UiNode.T("rs-t", string.Join(", ", p.team.Select(g.Name)))));
                }
                return B("rs-pop", null, sheet).SetId("m" + m);
            }

            protected virtual UiNode Rules()
            {
                UiNode Side(string icon, string colour, string name, string text)
                    => B("rs-side-card " + colour, null, Ic(icon), new UiNode { Type = "text", Text = name, Class = "rs-side-n" }, UiNode.T("rs-t", text));
                UiNode Step(int i, string name, string text)
                    => B("rs-step", null, UiNode.T("rs-step-n", i.ToString()), B("", null, UiNode.T("rs-step-h", name), UiNode.T("rs-t", text)));

                return B("rs-pop", null, B("rs-sheet", null,
                    Close("info"),
                    Label(L("How to play", "Как играть", "איך משחקים")),
                    UiNode.T("rs-h1", L("The Resistance", "Сопротивление", "המחתרת")),
                    UiNode.T("rs-t rs-mute", L(
                        "A game of trust and betrayal with secret roles, for 5 to 10 players. The Resistance runs missions; the spies sabotage them from within. Talk, watch how people vote, and trust no one too easily.",
                        "Игра о доверии и предательстве с тайными ролями для 5–10 игроков. Сопротивление выполняет миссии, а шпионы срывают их изнутри. Обсуждайте, следите за голосами и не доверяйте слишком легко.",
                        "משחק של אמון ובגידה עם תפקידים סודיים, ל-5 עד 10 שחקנים. חברי המחתרת מבצעים משימות, והמרגלים מחבלים בהן מבפנים. דברו, שימו לב להצבעות ואל תסמכו על אף אחד מהר מדי.")),
                    B("rs-sides", null,
                        Side("res", "rs-teal", L("The Resistance", "Сопротивление", "המחתרת"), L(
                            "The loyal majority. They win by completing 3 of the 5 missions. A loyal player knows only their own side.",
                            "Верное большинство. Побеждают, выполнив 3 из 5 миссий. Верный игрок знает только свою сторону.",
                            "הרוב הנאמן. מנצחים כשמשלימים 3 מתוך 5 משימות. שחקן נאמן יודע רק באיזה צד הוא עצמו.")),
                        Side("spy", "rs-red", L("The spies", "Шпионы", "המרגלים"), L(
                            "The hidden minority. They win by sabotaging 3 missions, or when 5 teams in a row are rejected. Spies know each other.",
                            "Скрытое меньшинство. Побеждают, сорвав 3 миссии, или если 5 команд подряд отклонены. Шпионы знают друг друга.",
                            "המיעוט הסמוי. מנצחים כשמכשילים 3 משימות, או כש-5 צוותים ברצף נדחים. המרגלים מכירים זה את זה."))),
                    Rule(L("Three steps in every round", "Три шага каждого раунда", "שלושה שלבים בכל סבב")),
                    Step(1, L("Team proposal", "Предложение команды", "הצעת צוות"), L(
                        "The leader picks who goes on the mission. The track shows how many players each mission needs.",
                        "Лидер выбирает, кто идёт на миссию. На шкале видно, сколько игроков нужно каждой миссии.",
                        "המנהיג בוחר מי יוצא למשימה. המסלול מציג כמה שחקנים נדרשים לכל משימה.")),
                    Step(2, L("Team vote", "Голосование", "הצבעה על הצוות"), L(
                        "Everyone votes for or against the team in secret, and the votes are revealed together. A majority sends the team; a tie rejects it and the next player leads.",
                        "Все тайно голосуют за или против, и голоса раскрываются одновременно. Большинство отправляет команду; при равенстве она отклонена, и лидером становится следующий игрок.",
                        "כולם מצביעים בסתר בעד או נגד, וההצבעות נחשפות יחד. רוב שולח את הצוות; תיקו פירושו דחייה, וההנהגה עוברת לשחקן הבא.")),
                    Step(3, L("The mission", "Миссия", "ביצוע המשימה"), L(
                        "Each team member secretly plays Success or Sabotage. Loyal players must play Success. One Sabotage fails the mission; a mission marked ×2 needs two.",
                        "Каждый участник тайно играет «Успех» или «Саботаж». Верные обязаны играть «Успех». Одного саботажа достаточно для провала; миссии с пометкой ×2 нужно два.",
                        "כל חבר צוות משחק בסתר הצלחה או חבלה. נאמנים חייבים לשחק הצלחה. חבלה אחת מכשילה את המשימה; במשימה שמסומנת ×2 נדרשות שתיים.")),
                    Btn("rs-btn", L("Games list", "Список игр", "רשימת המשחקים"), "@back"))).SetId("info");
            }
        }

        // ---- the record of one mission, read back from the history ----
        protected sealed record Proposal(string leader, List<string> team, bool approved, int yes, int no, List<(string id, bool yes)> votes);
        protected sealed record MissionRecData(bool success, int fails, List<string> cards, List<Proposal> proposals);

        protected MissionRecData MissionRec(int m)
        {
            bool success = false; int fails = 0;
            var cards = new List<string>();
            var proposals = new List<Proposal>();
            foreach (var rec in Attr("hist").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var f = rec.Split('|');
                if (f[1] != m.ToString()) continue;
                if (f[0] == "M")
                {
                    success = f[2] == "1"; fails = int.TryParse(f[3], out var x) ? x : 0;
                    cards = (f.Length > 4 ? f[4] : string.Join(",", Enumerable.Repeat("fail", fails))).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();   // a game stored before the cards were recorded knows only its fail cards
                }
                else if (f[0] == "P")
                    proposals.Add(new Proposal(f[2], f[3].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(), f[4] == "1",
                        int.Parse(f[5]), int.Parse(f[6]),
                        f[7].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(v => (v.Split(':')[0], v.Split(':')[1] == "1")).ToList()));
            }
            return new MissionRecData(success, fails, cards, proposals);
        }
    }
}
