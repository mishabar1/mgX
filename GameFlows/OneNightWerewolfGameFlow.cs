using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using MG.Server.Controllers;
using MG.Server.Database;
using MG.Server.Entities;
using MG.Server.Services;

namespace MG.Server.GameFlows
{
    // One Night Ultimate Werewolf — a single-round hidden-role social-deduction game (3..10 players).
    //
    // N players are dealt one card each from a deck of N+3; the 3 leftover cards go face-down to the
    // CENTER. One "night" happens: roles act in the official wake order (Werewolves → Minion →
    // Masons → Seer → Robber → Troublemaker → Drunk → Insomniac), some of them swapping cards
    // around. Then one day of discussion and ONE simultaneous vote; the player(s) with the most
    // votes die (2+ votes required). You are on the team of the card in front of you at the END of
    // the night — which may not be the one you were dealt.
    //
    // NIGHT MODEL (digital): instead of sequential wake phases — whose timing would leak who holds
    // which role — EVERY player privately submits one night decision simultaneously (roles with no
    // action just confirm "sleep"), and the server resolves the submissions in canonical wake order.
    // Without the Doppelgänger this is exactly equivalent to the physical game: every
    // information-gaining role (Werewolf/Minion/Mason/Seer/Robber) sees PRE-swap state, and the only
    // post-swap looker (Insomniac) is shown her card after resolution. The Doppelgänger is therefore
    // not in the deck (its mid-night role copy breaks the equivalence). There is no narrator: nobody
    // has to close their eyes, because every player looks at their own screen.
    //
    // A 2D game: there is no scene. All state lives in GameData.Attributes, and each viewer's whole
    // screen is built for them, in their language, by Screen2D. Card positions are keyed by player
    // id, plus "c1"/"c2"/"c3" for the center: "orig:<pos>" = the dealt card (drives who acts at
    // night), "cur:<pos>" = the card now there (drives teams/win conditions after the swaps).
    // "ninfo:<seat>" = what that seat was shown, one coded line each (see Ui.Fact / InfoEnglish).
    // Phases ("phase"): reveal → night → day → vote → over.
    public class OneNightWerewolfGameFlow : BaseGameFlow
    {
        private const int MAXSEATS = 10;
        public override int MinPlayers => 3;
        public override string? Css => "one_night_werewolf/ui.css";

        // ===================== SECRECY =====================
        // You do not know your OWN card either (the Robber/Troublemaker/Drunk may have swapped it),
        // so the card attributes are hidden from everyone — not just from other seats — until the
        // game is over. A viewer's screen says what that seat may know.
        public override bool HasHiddenInfo => true;

        /// <summary>Cards nobody may see yet. Keyed by position: a seat id, or "c1"/"c2"/"c3" for the centre.</summary>
        private static readonly string[] CardSecrets =
        {
            "orig:",   // the card dealt to this position — drives who acts at night
            "cur:",    // the card there NOW, after the night swaps — drives teams and win conditions
        };

        /// <summary>Secrets that belong to one seat: what you did at night, and what you were shown.</summary>
        private static readonly string[] SeatSecrets =
        {
            "nact:",   // this seat's submitted night action
            "npick:",  // the Troublemaker's two players, while she is still choosing
            "ninfo:",  // what the night showed this seat
            "vote:",   // votes are simultaneous; they are opened when the game ends
        };

        public override void RedactFor(GameData view, string? userId)
        {
            // Once it's over, everything is public — the reveal IS the endgame.
            if (view.GameStatus == GameStatusEnum.ENDED
                || view.Attributes?.GetValueOrDefault("over") == "1") return;

            var mine = SeatIdsOf(view, userId);
            RedactAllKeys(view, CardSecrets);              // including the viewer's own
            RedactOtherSeatKeys(view, SeatSecrets, mine);
        }

        // ============================ roles ============================
        private const string WEREWOLF = "werewolf";
        private const string MINION = "minion";
        private const string MASON = "mason";
        private const string SEER = "seer";
        private const string ROBBER = "robber";
        private const string TROUBLEMAKER = "troublemaker";
        private const string DRUNK = "drunk";
        private const string INSOMNIAC = "insomniac";
        private const string HUNTER = "hunter";
        private const string TANNER = "tanner";
        private const string VILLAGER = "villager";

        private static readonly HashSet<string> VILLAGE_TEAM = new()
            { VILLAGER, SEER, ROBBER, TROUBLEMAKER, DRUNK, INSOMNIAC, MASON, HUNTER };

        /// <summary>The order the cards are listed in: the order they wake at night, then those who sleep through it.</summary>
        private static readonly string[] WakeOrder =
            { WEREWOLF, MINION, MASON, SEER, ROBBER, TROUBLEMAKER, DRUNK, INSOMNIAC, VILLAGER, HUNTER, TANNER };

        private static readonly string[] Centers = { "c1", "c2", "c3" };

        // Deck = players + 3 center cards, growing with the seat count (all box roles except the
        // Doppelgänger — see the header note). Masons only ever enter as a pair.
        private static List<string> BuildDeck(int n)
        {
            var deck = new List<string> { WEREWOLF, WEREWOLF, SEER, ROBBER, TROUBLEMAKER, VILLAGER };
            if (n >= 4) deck.Add(INSOMNIAC);
            if (n >= 5) deck.Add(VILLAGER);
            if (n >= 6) deck.Add(DRUNK);
            if (n >= 7) deck.Add(MINION);
            if (n >= 8) deck.Add(HUNTER);
            if (n >= 9) deck.Add(TANNER);
            if (n >= 10) { deck.Remove(VILLAGER); deck.Add(MASON); deck.Add(MASON); }
            return deck;   // always n + 3
        }

        public OneNightWerewolfGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.ONE_NIGHT_WEREWOLF;
        }

        private static string Arg(ExecuteActionData d, string key)
            => d.args != null && d.args.TryGetValue(key, out var v) ? v : "";

        // ============================ lifecycle ============================
        protected override Task Create()
        {
            // Ten seats; only the occupied ones play (minimum 3).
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
            GameData.Attributes["order"] = string.Join(",", seats);

            // Deal: shuffle N+3 cards; one per player, the rest to the center.
            var deck = BuildDeck(n);
            for (int i = deck.Count - 1; i > 0; i--) { int j = rnd.Next(i + 1); (deck[i], deck[j]) = (deck[j], deck[i]); }

            var positions = seats.Concat(Centers).ToList();
            for (int i = 0; i < positions.Count; i++)
            {
                GameData.Attributes["orig:" + positions[i]] = deck[i];
                GameData.Attributes["cur:" + positions[i]] = deck[i];
            }

            // Passive night knowledge (what you'd learn just by opening your eyes at your wake call).
            var wolves = seats.Where(x => Orig(x) == WEREWOLF).ToList();
            var masons = seats.Where(x => Orig(x) == MASON).ToList();
            foreach (var id in seats)
            {
                switch (Orig(id))
                {
                    case WEREWOLF: AddInfo(id, "pack|" + string.Join(",", wolves.Where(x => x != id))); break;
                    case MINION:   AddInfo(id, "wolves|" + string.Join(",", wolves)); break;
                    case MASON:    AddInfo(id, "mason|" + string.Join(",", masons.Where(x => x != id))); break;
                }
            }

            GameData.Attributes["phase"] = "reveal";
            return Task.CompletedTask;
        }

        protected override Task EndGame() => Task.CompletedTask;
        protected override Task<bool> IsEndGame() => Task.FromResult(Over);

        protected override List<PlayerData> GetGameWinners()
        {
            var set = Csv("winnerIds").ToHashSet();
            return GameData.Players.Where(p => set.Contains(p.Id)).ToList();
        }

        // ============================ player actions ============================
        [GameAction] public async Task Ready(ExecuteActionData d)    { DoAck(d.Player!.Id); await Task.CompletedTask; }
        [GameAction] public async Task Night(ExecuteActionData d)    { DoNight(d.Player!.Id, Arg(d, "act")); await Task.CompletedTask; }
        [GameAction] public async Task Pick(ExecuteActionData d)     { DoPick(d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }
        [GameAction] public async Task DayReady(ExecuteActionData d) { DoDayReady(d.Player!.Id); await Task.CompletedTask; }
        [GameAction] public async Task Vote(ExecuteActionData d)     { DoVote(d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }

        // ============================ AI ============================
        // A bot decides two things: what it does at night, and whom it votes for. With a language
        // model switched on (Services/Llm.cs) the model decides, knowing exactly what that seat
        // knows and nothing more; without one, or when it is late or answers nonsense, the built-in
        // rules below decide. Bots do not talk, and hear nothing of the day's discussion.
        public override bool IsAITurn(PlayerData player)
        {
            var id = player.Id;
            if (Over || !IsOccupied(id)) return false;
            return Phase switch
            {
                "reveal" => Attr("ack:" + id) != "1",
                "night"  => !HasActed(id),
                "day"    => Attr("ready:" + id) != "1",
                "vote"   => Attr("vote:" + id) == "",
                _        => false,
            };
        }

        /// <summary>What a bot thought, and the phase it thought it in. If the game has moved on meanwhile, the thought is dropped.</summary>
        private sealed record Thought(string phase, JsonElement? answer);

        protected override Func<Task<object?>>? PrepareAI(PlayerData player)
        {
            if (!IsAITurn(player) || Phase == "reveal") return null;   // looking at one's card takes no thought
            var id = player.Id;
            string phase = Phase;

            // The question, if this is a decision the model makes. A card with nothing to do at
            // night has no choice to make.
            string? question = null; object? schema = null;
            if (Llm.On && phase == "night" && NightOptions(id) is { Count: > 1 } options)
            {
                var says = options.Select(o => o.say).ToArray();
                question = "It is the night. Choose what you do. "
                         + "Answer as JSON: {\"why\": one short sentence, \"action\": one of " + string.Join(", ", says.Select(x => "\"" + x + "\"")) + "}.";
                schema = Schema("action", new { type = "string", @enum = says });
            }
            else if (Llm.On && phase == "vote")
            {
                question = "The night and the day are over, and everyone votes at once. You could not hear the discussion, so decide from what you know. "
                         + "Name the player you vote to kill. Answer as JSON: {\"why\": one short sentence, \"target\": the letter of that player}.";
                schema = Schema("target", new { type = "string", @enum = Occupied().Where(x => x != id).Select(Letter).ToArray() });
            }
            string brief = question == null ? "" : Brief(id) + "\n\n" + question;
            int pause = Random.Shared.Next(900, 2600);   // nobody at a table answers in no time

            return async () =>
            {
                var clock = Stopwatch.StartNew();
                JsonElement? answer = question == null ? null : await Llm.Ask("werewolf." + phase, AiRules, brief, schema!);
                if (clock.ElapsedMilliseconds < pause) await Task.Delay(pause - (int)clock.ElapsedMilliseconds);
                return new Thought(phase, answer);
            };
        }

        protected override async Task<bool> PlayAI(PlayerData player, Random rnd, object? thought)
        {
            await Task.CompletedTask;
            if (!IsAITurn(player)) return false;
            var id = player.Id;
            JsonElement? answer = thought is Thought t && t.phase == Phase ? t.answer : null;
            switch (Phase)
            {
                case "reveal":
                    DoAck(id);
                    break;
                case "night":
                    string? said = Word(answer, "action");
                    DoNight(id, NightOptions(id).Where(o => o.say == said).Select(o => o.act).FirstOrDefault() ?? AiPickNightAction(id, rnd));
                    break;
                case "day":
                    DoDayReady(id);
                    break;
                case "vote":
                    string? named = Word(answer, "target");
                    DoVote(id, Occupied().FirstOrDefault(x => x != id && Letter(x) == named) ?? AiPickVote(id, rnd));
                    break;
            }
            return true;
        }

        /// <summary>Everything this seat may do tonight: the words the model is offered, and the action each stands for.</summary>
        private List<(string say, string act)> NightOptions(string id)
        {
            var occ = Occupied();
            var others = occ.Where(x => x != id).ToList();
            var o = new List<(string say, string act)>();
            switch (Orig(id))
            {
                case WEREWOLF when occ.Count(x => Orig(x) == WEREWOLF) == 1:
                    foreach (var c in Centers) o.Add(($"look at centre card {c[1..]}", "peek:" + c));
                    break;
                case SEER:
                    foreach (var x in others) o.Add(($"look at the card of {Letter(x)}", "seerp:" + x));
                    foreach (var pair in new[] { "c1,c2", "c1,c3", "c2,c3" }) o.Add(($"look at centre cards {pair[1]} and {pair[4]}", "seerc:" + pair));
                    break;
                case ROBBER:
                    foreach (var x in others) o.Add(($"swap cards with {Letter(x)}", "rob:" + x));
                    break;
                case TROUBLEMAKER:
                    for (int i = 0; i < others.Count; i++)
                        for (int j = i + 1; j < others.Count; j++)
                            o.Add(($"swap the cards of {Letter(others[i])} and {Letter(others[j])}", $"tm:{others[i]},{others[j]}"));
                    break;
                case DRUNK:
                    foreach (var c in Centers) o.Add(($"swap with centre card {c[1..]}", "drunk:" + c));
                    return o;   // the Drunk MUST exchange
            }
            o.Add(("do nothing", "sleep"));
            return o;
        }

        private string AiPickNightAction(string id, Random rnd)
        {
            var others = Occupied().Where(x => x != id).ToList();
            string Pick() => others[rnd.Next(others.Count)];
            switch (Orig(id))
            {
                case WEREWOLF:
                    return Occupied().Count(x => Orig(x) == WEREWOLF) == 1 ? "peek:c" + (rnd.Next(3) + 1) : "sleep";
                case SEER:
                    if (rnd.NextDouble() < 0.7) return "seerp:" + Pick();
                    var pairs = new[] { "c1,c2", "c1,c3", "c2,c3" };
                    return "seerc:" + pairs[rnd.Next(3)];
                case ROBBER: return "rob:" + Pick();
                case TROUBLEMAKER:
                    if (others.Count < 2) return "sleep";
                    var a = Pick(); string b; do { b = Pick(); } while (b == a);
                    return "tm:" + a + "," + b;
                case DRUNK: return "drunk:c" + (rnd.Next(3) + 1);
                default: return "sleep";
            }
        }

        // Vote with only the knowledge this seat could FAIRLY have (its own deal + its night info).
        private string AiPickVote(string id, Random rnd)
        {
            var others = Occupied().Where(x => x != id).ToList();
            string orig = Orig(id);
            string act = Attr("nact:" + id);

            bool wolfTeam = false;
            var knownWolves = new List<string>();

            if (orig == WEREWOLF) { wolfTeam = true; knownWolves = others.Where(x => Orig(x) == WEREWOLF).ToList(); }
            else if (orig == MINION) { wolfTeam = true; knownWolves = others.Where(x => Orig(x) == WEREWOLF).ToList(); }
            else if (orig == ROBBER && act.StartsWith("rob:") && Orig(act.Substring(4)) == WEREWOLF)
                wolfTeam = true;   // stole a Werewolf card — now on the wolf team
            else if (orig == INSOMNIAC && Cur(id) == WEREWOLF)
                wolfTeam = true;   // woke up holding a Werewolf card

            if (wolfTeam)
            {
                var innocents = others.Where(x => !knownWolves.Contains(x)).ToList();
                return innocents.Count > 0 ? innocents[rnd.Next(innocents.Count)] : others[rnd.Next(others.Count)];
            }

            // Seer who saw a Werewolf card on a player: vote them.
            if (orig == SEER && act.StartsWith("seerp:"))
            {
                var target = act.Substring(6);
                if (Orig(target) == WEREWOLF && others.Contains(target)) return target;
            }
            return others[rnd.Next(others.Count)];
        }

        // ---- what the model is told ----
        private const string AiRules =
            "You are one of the players in a game of One Night Ultimate Werewolf, a hidden-role game that lasts one night and one day. You play to win for your own side.\n"
          + "Every player is dealt one card, and three more cards lie face down in the centre. At night the cards act in this order: "
          + "the Werewolves see each other (a lone Werewolf may look at one centre card); the Minion sees the Werewolves; the Masons see each other; "
          + "the Seer looks at one player's card or at two centre cards; the Robber may swap cards with a player and looks at the new card; "
          + "the Troublemaker may swap the cards of two other players without looking; the Drunk swaps with a centre card without looking; "
          + "the Insomniac looks at her own card at the end of the night.\n"
          + "A swapped card stays swapped: a player is on the side of the card in front of them at the end of the night, and may not know which that is. "
          + "What a player saw at night was true at that moment, before the later swaps.\n"
          + "Then everyone votes at once. The player with the most votes dies if they have at least two; tied players all die. If the Hunter dies, the player he voted for dies too.\n"
          + "The Village wins if at least one Werewolf dies. The Werewolves and the Minion win if no Werewolf dies. "
          + "If no player holds a Werewolf card, the Village wins only if nobody dies, and the Minion wins if another player dies. "
          + "The Tanner wins only if he dies himself, and then the Werewolves lose.\n"
          + "Play like a strong human player. Use what you know: on the Village side, vote for a player you know holds a Werewolf card; "
          + "on the Werewolf side, vote for anyone else. A Robber who took a Werewolf card is a Werewolf now. On the Village side, a player you know does not hold a Werewolf card is the last one to vote for. With nothing to go on, choose sensibly.\n"
          + "Answer with JSON only.";

        // Players are named to the model by a letter, in seating order: names can repeat or be odd.
        private string Letter(string id) => ((char)('A' + Math.Max(0, Occupied().IndexOf(id)))).ToString();
        private static string English(string role) => role.Length == 0 ? "?" : char.ToUpper(role[0]) + role[1..];

        /// <summary>Everything this seat knows: the cards in the game, its own card, and what the night showed it.</summary>
        private string Brief(string id)
        {
            var deck = Deck();
            var s = new StringBuilder();
            s.AppendLine("Players, in seating order: " + string.Join(", ", Occupied().Select(x => Letter(x) + " " + Name(x) + (x == id ? " (you)" : ""))) + ".");
            s.AppendLine("The cards in this game (one for each player, three face down in the centre): "
                + string.Join(", ", WakeOrder.Select(r => (r, c: deck.Count(x => x == r))).Where(x => x.c > 0).Select(x => x.c > 1 ? $"{x.c} x {English(x.r)}" : English(x.r))) + ".");
            s.AppendLine($"You are {Letter(id)}. The card you were dealt: {English(Orig(id))}.");
            foreach (var line in Info(id)) s.AppendLine(InfoEnglish(line));
            return s.ToString().TrimEnd();
        }

        /// <summary>One line of what a seat was shown at night, for the model.</summary>
        private string InfoEnglish(string line)
        {
            var f = line.Split('|');
            string Who(string csv) => string.Join(", ", csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Letter));
            return f[0] switch
            {
                "pack"   => f[1] == "" ? "You are the only Werewolf among the players." : $"The other Werewolf: {Who(f[1])}.",
                "wolves" => f[1] == "" ? "No player is a Werewolf: you win if any other player dies." : $"The Werewolves are: {Who(f[1])}. They do not know you.",
                "mason"  => f[1] == "" ? "You are the only Mason among the players." : $"The other Mason: {Who(f[1])}.",
                "peek"   => $"You looked at centre card {f[1][1..]}: {English(f[2])}.",
                "seerp"  => $"You looked at the card of {Letter(f[1])}: {English(f[2])}.",
                "rob"    => $"You swapped cards with {Letter(f[1])} and looked at your new card: {English(f[2])}. You are on that card's side now, and {Letter(f[1])} holds the Robber card.",
                "tm"     => $"You swapped the cards of {Letter(f[1])} and {Letter(f[2])} without looking at them.",
                "drunk"  => $"You swapped your card with centre card {f[1][1..]} without looking: you do not know what you are now.",
                "dawn"   => $"At the end of the night you looked at your own card: {English(f[1])}.",
                _        => "",
            };
        }

        // ============================ state mutation / rules ============================

        // The state machine only means something once StartGame has dealt (and stops once the
        // game ends).
        private bool Playing => GameData.GameStatus == GameStatusEnum.PLAY && GameData.Attributes.ContainsKey("order");

        // A phase completes when every occupied seat has submitted. A seat can VACATE mid-game
        // (JoinGame can flip it to EMPTY_SEAT), so completion is checked here, after every mutation.
        private void TryAdvancePhase()
        {
            var occ = Occupied();
            if (occ.Count == 0) return;
            switch (Phase)
            {
                case "reveal":
                    if (occ.All(x => Attr("ack:" + x) == "1")) GameData.Attributes["phase"] = "night";
                    break;
                case "night":
                    if (occ.All(HasActed)) ResolveNight();
                    break;
                case "day":
                    if (occ.All(x => Attr("ready:" + x) == "1")) GameData.Attributes["phase"] = "vote";
                    break;
                case "vote":
                    if (occ.All(x => Attr("vote:" + x) != "")) ResolveVotes();
                    break;
            }
        }

        private void DoAck(string id)
        {
            if (!Playing || Phase != "reveal" || !IsOccupied(id)) return;
            GameData.Attributes["ack:" + id] = "1";
            TryAdvancePhase();
        }

        // The Troublemaker marks her two players one tap at a time; the swap itself is a Night action.
        private void DoPick(string id, string seat)
        {
            if (!Playing || Phase != "night" || Orig(id) != TROUBLEMAKER || HasActed(id)) return;
            if (seat == id || !IsOccupied(seat)) return;
            var picks = Csv("npick:" + id);
            if (!picks.Remove(seat))
            {
                if (picks.Count == 2) return;
                picks.Add(seat);
            }
            GameData.Attributes["npick:" + id] = string.Join(",", picks);
        }

        // One night decision per player, validated against the DEALT role, resolved when all are in.
        private void DoNight(string id, string act)
        {
            if (!Playing || Phase != "night" || !IsOccupied(id)) return;
            if (HasActed(id)) return;   // one action each
            if (string.IsNullOrEmpty(act)) return;

            string orig = Orig(id);
            var occ = Occupied();
            bool ok = false;

            if (act == "sleep")
            {
                ok = orig != DRUNK;   // the Drunk MUST exchange with a center card
            }
            else if (act.StartsWith("peek:c"))
            {
                // Lone werewolf only: peek one center card.
                string c = act.Substring(5);
                ok = orig == WEREWOLF && occ.Count(x => Orig(x) == WEREWOLF) == 1 && IsCenter(c);
                if (ok) AddInfo(id, $"peek|{c}|{Cur(c)}");
            }
            else if (act.StartsWith("seerp:"))
            {
                var target = act.Substring(6);
                ok = orig == SEER && target != id && occ.Contains(target);
                if (ok) AddInfo(id, $"seerp|{target}|{Cur(target)}");
            }
            else if (act.StartsWith("seerc:"))
            {
                var cs = act.Substring(6).Split(',');
                ok = orig == SEER && cs.Length == 2 && cs[0] != cs[1] && cs.All(IsCenter);
                if (ok) foreach (var c in cs) AddInfo(id, $"peek|{c}|{Cur(c)}");
            }
            else if (act.StartsWith("rob:"))
            {
                var target = act.Substring(4);
                ok = orig == ROBBER && target != id && occ.Contains(target);
                // The Robber takes the target's (pre-swap) card and looks at it. Recorded now; the
                // actual swap is applied in wake order at resolution.
                if (ok) AddInfo(id, $"rob|{target}|{Cur(target)}");
            }
            else if (act.StartsWith("tm:"))
            {
                var ps = act.Substring(3).Split(',', StringSplitOptions.RemoveEmptyEntries);
                ok = orig == TROUBLEMAKER && ps.Length == 2 && ps[0] != ps[1]
                     && ps.All(x => x != id && occ.Contains(x));
                if (ok)
                {
                    act = "tm:" + ps[0] + "," + ps[1];   // store the CANONICAL form of what was validated
                    AddInfo(id, $"tm|{ps[0]}|{ps[1]}");
                }
            }
            else if (act.StartsWith("drunk:c"))
            {
                string c = act.Substring(6);
                ok = orig == DRUNK && IsCenter(c);
                if (ok) AddInfo(id, "drunk|" + c);
            }

            if (!ok) return;
            GameData.Attributes["nact:" + id] = act;
            GameData.Attributes.Remove("npick:" + id);
            TryAdvancePhase();
        }

        // Apply the submitted swaps in the official wake order: Robber → Troublemaker → Drunk,
        // then show the Insomniac her (possibly new) card.
        private void ResolveNight()
        {
            var occ = Occupied();

            var robber = occ.FirstOrDefault(x => Orig(x) == ROBBER);
            if (robber != null)
            {
                var act = Attr("nact:" + robber);
                if (act.StartsWith("rob:")) SwapCards(robber, act.Substring(4));
            }

            var tm = occ.FirstOrDefault(x => Orig(x) == TROUBLEMAKER);
            if (tm != null)
            {
                var act = Attr("nact:" + tm);
                if (act.StartsWith("tm:"))
                {
                    var ps = act.Substring(3).Split(',');
                    SwapCards(ps[0], ps[1]);
                }
            }

            var drunk = occ.FirstOrDefault(x => Orig(x) == DRUNK);
            if (drunk != null)
            {
                var act = Attr("nact:" + drunk);
                if (act.StartsWith("drunk:")) SwapCards(drunk, act.Substring(6));
            }

            var insomniac = occ.FirstOrDefault(x => Orig(x) == INSOMNIAC);
            if (insomniac != null) AddInfo(insomniac, "dawn|" + Cur(insomniac));

            GameData.Attributes["phase"] = "day";
        }

        private void DoDayReady(string id)
        {
            if (!Playing || Phase != "day" || !IsOccupied(id)) return;
            GameData.Attributes["ready:" + id] = "1";
            TryAdvancePhase();
        }

        // A vote can be changed until the last one is in; then they are all opened together.
        private void DoVote(string id, string target)
        {
            if (!Playing || Phase != "vote" || !IsOccupied(id)) return;
            if (target == id || !IsOccupied(target)) return;   // must point at someone else
            GameData.Attributes["vote:" + id] = target;
            TryAdvancePhase();
        }

        private void ResolveVotes()
        {
            var occ = Occupied();
            var counts = occ.ToDictionary(x => x, _ => 0);
            foreach (var v in occ)
            {
                // A vote's target can have vacated its seat between casting and resolution — such votes just lapse.
                var t = Attr("vote:" + v);
                if (counts.ContainsKey(t)) counts[t]++;
            }

            // Most votes die (ties all die) — but somebody must have at least 2 votes, otherwise
            // no one dies.
            int max = counts.Values.Max();
            var deaths = new HashSet<string>();
            if (max >= 2)
                foreach (var kv in counts)
                    if (kv.Value == max) deaths.Add(kv.Key);

            // Hunter: if the Hunter dies, whoever the Hunter voted for dies too (loop in case a
            // chain ever becomes possible).
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var d in deaths.ToList())
                    if (Cur(d) == HUNTER)
                    {
                        var t = Attr("vote:" + d);
                        if (occ.Contains(t) && deaths.Add(t)) changed = true;
                    }
            }

            GameData.Attributes["deaths"] = string.Join(",", occ.Where(deaths.Contains));
            GameData.Attributes["over"] = "1";
            GameData.Attributes["phase"] = "over";
            var winners = Ending().winners;
            GameData.Attributes["winnerIds"] = string.Join(",", occ.Where(winners.Contains));
        }

        /// <summary>How the game ended, read from who died and the cards as they lie.</summary>
        private sealed record End(HashSet<string> deaths, bool tannerDied, bool wolfDied, bool village, bool wolves, bool minion, HashSet<string> winners);

        // Win conditions (teams = the card in front of you NOW).
        private End Ending()
        {
            var occ = Occupied();
            var deaths = Csv("deaths").ToHashSet();
            var wolfSeats = occ.Where(x => Cur(x) == WEREWOLF).ToList();
            bool wolfDied = deaths.Any(x => Cur(x) == WEREWOLF);
            bool tannerDied = deaths.Any(x => Cur(x) == TANNER);

            bool village = wolfDied || (wolfSeats.Count == 0 && deaths.Count == 0);
            bool wolves = wolfSeats.Count > 0 && !wolfDied && !tannerDied;
            bool minion = wolfSeats.Count == 0 && occ.Any(x => Cur(x) == MINION) && deaths.Any(x => Cur(x) != MINION);

            var winners = new HashSet<string>();
            if (village) winners.UnionWith(occ.Where(x => VILLAGE_TEAM.Contains(Cur(x))));
            if (wolves) winners.UnionWith(occ.Where(x => Cur(x) == WEREWOLF || Cur(x) == MINION));
            if (minion) winners.UnionWith(occ.Where(x => Cur(x) == MINION));
            winners.UnionWith(deaths.Where(x => Cur(x) == TANNER));   // the Tanner wins by dying
            return new End(deaths, tannerDied, wolfDied, village, wolves, minion, winners);
        }

        public override string ResultText(string lang) => Over ? Result(lang).head : "";

        /// <summary>The ending in words: who won, and why.</summary>
        private (string head, string detail) Result(string lang)
        {
            var e = Ending();
            string L(string en, string ru, string he) => T(lang, en, ru, he);
            string villageWins = L("The Village wins", "Деревня побеждает", "הכפר מנצח");
            string dead = string.Join(", ", Occupied().Where(x => e.deaths.Contains(x) && Cur(x) == WEREWOLF).Select(Name));

            if (e.tannerDied)
                return (L("The Tanner wins", "Кожевник побеждает", "הבורסקי מנצח"),
                    L("He wanted to die, and the village obliged.", "Он хотел умереть — и деревня ему помогла.", "הוא רצה למות, והכפר נענה.") + " "
                    + (e.wolfDied ? L("The Village wins too: a Werewolf is dead.", "Деревня тоже побеждает: оборотень убит.", "גם הכפר מנצח: איש זאב מת.")
                                  : L("The Werewolves lose.", "Оборотни проигрывают.", "אנשי הזאב מפסידים."))
                    + (e.minion ? " " + L("The Minion wins too.", "Приспешник тоже побеждает.", "גם המשרת מנצח.") : ""));
            if (e.village && e.wolfDied)
                return (villageWins, L($"A Werewolf is dead: {dead}.", $"Оборотень убит: {dead}.", $"איש זאב מת: {dead}."));
            if (e.village)
                return (villageWins, L("There was no Werewolf among the players, and nobody died.", "Среди игроков не было оборотней, и никто не умер.", "לא היה איש זאב בין השחקנים, ואף אחד לא מת."));
            if (e.wolves)
                return (L("The Werewolves win", "Оборотни побеждают", "אנשי הזאב מנצחים"),
                    e.deaths.Count == 0 ? L("Nobody died.", "Никто не умер.", "אף אחד לא מת.") : L("No Werewolf died.", "Ни один оборотень не умер.", "אף איש זאב לא מת."));
            if (e.minion)
                return (L("The Minion wins", "Приспешник побеждает", "המשרת מנצח"),
                    L("The Werewolves were all in the centre, and somebody else died.", "Все оборотни лежали в центре, а умер кто-то другой.", "כל אנשי הזאב היו במרכז, ומישהו אחר מת."));
            return (L("Nobody wins", "Никто не побеждает", "אף אחד לא מנצח"),
                L("There was no Werewolf among the players, and an innocent died.", "Среди игроков не было оборотней, а умер невиновный.", "לא היה איש זאב בין השחקנים, וחף מפשע מת."));
        }

        private void SwapCards(string a, string b)
        {
            var ka = "cur:" + a; var kb = "cur:" + b;
            (GameData.Attributes[ka], GameData.Attributes[kb]) = (GameData.Attributes[kb], GameData.Attributes[ka]);
        }

        // ============================ helpers ============================
        private string Attr(string k) => GameData.Attributes.GetValueOrDefault(k, "");
        private List<string> Csv(string k) => Attr(k).Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        private string Phase => GameData.Attributes.GetValueOrDefault("phase", "reveal");
        private bool Over => GameData.Attributes.ContainsKey("over");
        private string Orig(string pos) => Attr("orig:" + pos);
        private string Cur(string pos) => Attr("cur:" + pos);
        private static bool IsCenter(string pos) => Centers.Contains(pos);
        private bool HasActed(string id) => GameData.Attributes.ContainsKey("nact:" + id);

        private void AddInfo(string id, string line)
        {
            var cur = Attr("ninfo:" + id);
            GameData.Attributes["ninfo:" + id] = cur == "" ? line : cur + "\n" + line;
        }
        /// <summary>What this seat was shown at night, one coded line each.</summary>
        private string[] Info(string id) => Attr("ninfo:" + id).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        /// <summary>The cards that were dealt: to the players and to the centre. Which cards are in the game is public.</summary>
        private List<string> Deck() => Csv("order").Concat(Centers).Select(Orig).Where(r => r != "").ToList();

        private List<string> Occupied()
        {
            var stored = Attr("order");
            if (stored != "")
                return stored.Split(',', StringSplitOptions.RemoveEmptyEntries)
                             .Where(id => GameData.Players.Any(p => p.Id == id && p.Type != PlayerTypeEnum.EMPTY_SEAT))
                             .ToList();
            return GameData.Players.Where(p => p.Type != PlayerTypeEnum.EMPTY_SEAT).Select(p => p.Id).ToList();
        }

        private bool IsOccupied(string id) => Occupied().Contains(id);

        private string Name(string id)
        {
            var p = GameData.Players.Find(x => x.Id == id);
            return p != null ? PlayerDisplayName(p) : "?";
        }

        // =====================================================================================
        // THE SCREEN. One viewer's whole screen, in their language. The look is
        // GameContent/games/one_night_werewolf/ui.css; the client only draws it.
        // =====================================================================================
        public override List<UiNode>? Screen2D(string? userId, string lang) => new Ui(this, userId, lang).Build();

        private sealed class Ui : TableUi
        {
            private readonly OneNightWerewolfGameFlow g;
            private const string Art = "one_night_werewolf/";

            public Ui(OneNightWerewolfGameFlow flow, string? userId, string lang) : base(flow, userId, lang, flow.Occupied())
            {
                g = flow;
            }

            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Gather the village", "Соберите деревню", "אספו את הכפר"),
                "begin"      => L("Start the night", "Начать ночь", "התחל את הלילה"),
                "eyesOnly"   => L("Eyes only · {0}", "Только для вас · {0}", "לעיניך בלבד · {0}"),
                "classified" => L("Your card is face down", "Ваша карта закрыта", "הקלף שלך הפוך"),
                _ => key,
            };

            // ---- the cards: their names, what they do, their pictures ----
            private string RoleName(string role) => role switch
            {
                WEREWOLF     => L("Werewolf", "Оборотень", "איש זאב"),
                MINION       => L("Minion", "Приспешник", "משרת"),
                MASON        => L("Mason", "Масон", "בונה חופשי"),
                SEER         => L("Seer", "Провидица", "חוזה"),
                ROBBER       => L("Robber", "Грабитель", "שודד"),
                TROUBLEMAKER => L("Troublemaker", "Смутьян", "עושה צרות"),
                DRUNK        => L("Drunk", "Пьяница", "שיכור"),
                INSOMNIAC    => L("Insomniac", "Бессонница", "נדודי שינה"),
                HUNTER       => L("Hunter", "Охотник", "צייד"),
                TANNER       => L("Tanner", "Кожевник", "בורסקי"),
                VILLAGER     => L("Villager", "Житель", "כפרי"),
                _ => "?",
            };

            private string RoleText(string role) => role switch
            {
                WEREWOLF     => L("At night the Werewolves see each other. Do not get killed.", "Ночью оборотни видят друг друга. Не дайте себя убить.", "בלילה אנשי הזאב רואים זה את זה. אל תיתן שיהרגו אותך."),
                MINION       => L("You see the Werewolves; they do not see you. You win with them, even if you die.", "Вы видите оборотней, а они вас — нет. Вы побеждаете вместе с ними, даже если умрёте.", "אתה רואה את אנשי הזאב, והם לא רואים אותך. אתה מנצח איתם, גם אם תמות."),
                MASON        => L("The two Masons see each other at night.", "Два масона ночью видят друг друга.", "שני הבונים החופשיים רואים זה את זה בלילה."),
                SEER         => L("At night you may look at one player's card, or at two cards in the centre.", "Ночью можно посмотреть карту одного игрока или две карты в центре.", "בלילה אפשר להציץ בקלף של שחקן אחד, או בשני קלפים במרכז."),
                ROBBER       => L("At night you may swap cards with a player and look at your new card. You become that card.", "Ночью можно обменяться картой с игроком и посмотреть свою новую карту. Вы становитесь этой картой.", "בלילה אפשר להחליף קלף עם שחקן ולהסתכל בקלף החדש. אתה הופך לקלף הזה."),
                TROUBLEMAKER => L("At night you may swap the cards of two other players, without looking at them.", "Ночью можно поменять местами карты двух других игроков, не глядя в них.", "בלילה אפשר להחליף בין הקלפים של שני שחקנים אחרים, בלי להסתכל בהם."),
                DRUNK        => L("At night you swap your card with one from the centre, without looking. You do not know who you become.", "Ночью вы меняете свою карту на одну из центра, не глядя. Кем вы стали — неизвестно.", "בלילה אתה מחליף את הקלף שלך באחד מהמרכז, בלי להסתכל. אינך יודע למי הפכת."),
                INSOMNIAC    => L("At the end of the night you look at your card again, to see whether it was swapped.", "В конце ночи вы снова смотрите свою карту: не подменили ли её.", "בסוף הלילה אתה מסתכל שוב בקלף שלך, לראות אם הוחלף."),
                HUNTER       => L("If you die, the player you voted for dies too.", "Если вы умираете, умирает и тот, против кого вы голосовали.", "אם אתה מת, מת גם השחקן שהצבעת נגדו."),
                TANNER       => L("You win only if you die. Then the Werewolves lose.", "Вы побеждаете, только если умрёте. Тогда оборотни проигрывают.", "אתה מנצח רק אם אתה מת. אז אנשי הזאב מפסידים."),
                _            => L("Nothing to do at night. Listen and think by day.", "Ночью делать нечего. Днём слушайте и думайте.", "אין מה לעשות בלילה. ביום — להקשיב ולחשוב."),
            };

            private string TeamName(string role) => role switch
            {
                WEREWOLF or MINION => L("Werewolf team", "Команда оборотней", "קבוצת אנשי הזאב"),
                TANNER             => L("On his own", "Сам по себе", "לבדו"),
                _                  => L("Village team", "Команда деревни", "קבוצת הכפר"),
            };
            private static string Colour(string role) => role switch { WEREWOLF or MINION => "ui-red", TANNER => "ui-amber", _ => "ui-teal" };
            private static UiNode Card(string role) => UiNode.Img("ww-card", Art + role + ".webp");
            private static UiNode Token(string role) => UiNode.Img("ww-token", Art + "token_" + role + ".webp");

            /// <summary>The cards of a game, each once, with how many of it there are.</summary>
            private UiNode Cards(List<string> deck, string label)
                => B("ww-roles", null, Label(label), B("ui-row", null, WakeOrder.Where(deck.Contains).Select(r =>
                {
                    int c = deck.Count(x => x == r);
                    return (UiNode?)B("ww-role", null, Token(r), UiNode.T("ww-role-n", RoleName(r) + (c > 1 ? " ×" + c : "")));
                }).ToArray()));

            // ---- what a seat was shown at night ----
            private UiNode Fact(string line)
            {
                var f = line.Split('|');
                string Who(string csv) => string.Join(", ", csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Name));
                string? role = null; string text;
                switch (f[0])
                {
                    case "pack":
                        text = f[1] == "" ? L("You are the only Werewolf.", "Вы единственный оборотень.", "אתה איש הזאב היחיד.")
                                          : L($"The other Werewolf: {Who(f[1])}", $"Второй оборотень: {Who(f[1])}", $"איש הזאב השני: {Who(f[1])}");
                        break;
                    case "wolves":
                        text = f[1] == "" ? L("No player is a Werewolf. You win if anyone else dies.", "Среди игроков нет оборотней. Вы побеждаете, если умрёт кто-то другой.", "אין איש זאב בין השחקנים. אתה מנצח אם מישהו אחר מת.")
                                          : L($"The Werewolves: {Who(f[1])}", $"Оборотни: {Who(f[1])}", $"אנשי הזאב: {Who(f[1])}");
                        break;
                    case "mason":
                        text = f[1] == "" ? L("You are the only Mason. The other Mason card is in the centre.", "Вы единственный масон. Вторая карта масона лежит в центре.", "אתה הבונה החופשי היחיד. הקלף השני במרכז.")
                                          : L($"The other Mason: {Who(f[1])}", $"Второй масон: {Who(f[1])}", $"הבונה החופשי השני: {Who(f[1])}");
                        break;
                    case "peek":
                        role = f[2];
                        text = L($"Centre card {f[1][1..]}: {RoleName(role)}", $"Карта {f[1][1..]} в центре: {RoleName(role)}", $"קלף {f[1][1..]} במרכז: {RoleName(role)}");
                        break;
                    case "seerp":
                        role = f[2];
                        text = L($"The card of {Name(f[1])}: {RoleName(role)}", $"Карта игрока {Name(f[1])}: {RoleName(role)}", $"הקלף של {Name(f[1])}: {RoleName(role)}");
                        break;
                    case "rob":
                        role = f[2];
                        text = L($"You robbed {Name(f[1])}. Your card now: {RoleName(role)}", $"Вы ограбили игрока {Name(f[1])}. Теперь ваша карта: {RoleName(role)}", $"שדדת את {Name(f[1])}. הקלף שלך עכשיו: {RoleName(role)}");
                        break;
                    case "tm":
                        text = L($"You swapped the cards of {Name(f[1])} and {Name(f[2])}.", $"Вы поменяли местами карты игроков {Name(f[1])} и {Name(f[2])}.", $"החלפת בין הקלפים של {Name(f[1])} ושל {Name(f[2])}.");
                        break;
                    case "drunk":
                        text = L($"You took centre card {f[1][1..]}. You do not know what it is.", $"Вы взяли карту {f[1][1..]} из центра. Что это за карта — неизвестно.", $"לקחת את קלף {f[1][1..]} מהמרכז. אינך יודע מה הוא.");
                        break;
                    default:   // "dawn"
                        role = f[1];
                        text = L($"At dawn your card is: {RoleName(role)}", $"На рассвете ваша карта: {RoleName(role)}", $"עם שחר הקלף שלך: {RoleName(role)}");
                        break;
                }
                return B("ww-fact", null, role == null ? null : Token(role), UiNode.T("", text));
            }

            private UiNode? Facts(string id)
            {
                var lines = g.Info(id);
                return lines.Length == 0 ? null : B("ww-info", null, lines.Select(l => (UiNode?)Fact(l)).ToArray());
            }

            /// <summary>The player has looked at their card, and the game is on: from then on it stays one tap away.</summary>
            private bool RoleSeen => me != null && started && !g.Over && !(g.Phase == "reveal" && g.Attr("ack:" + me) != "1");

            // ---- the whole screen ----
            public List<UiNode> Build()
            {
                string tint = "";
                List<UiNode?> body;
                if (!started) body = WaitingRoom();
                else if (g.Over)
                {
                    var e = g.Ending();
                    body = OverScreen(e);
                    tint = e.village ? " res-tint" : e.wolves || e.minion ? " spy-tint" : "";
                }
                else body = g.Phase switch
                {
                    "reveal" => me != null && g.Attr("ack:" + me) != "1" ? Secret() : Dusk(),
                    "night"  => NightScreen(),
                    "day"    => DayScreen(),
                    _        => VoteScreen(),
                };

                body.Add(Voice());   // the voice controls: at the bottom of every screen
                var frame = B("ui-frame" + tint, null, Columns(body).ToArray());
                frame.Add(Rules());
                if (RoleSeen)   // the player's own card again: a sheet only they can open, and it opens locked, like at the start
                    frame.Add(B("ui-pop", null, B("ui-sheet ui-mine", null, Close("mine"),
                        B("ui-secret", null, Locked("mine.role"), B("ui-center ui-role", null, RoleFacts().ToArray())).SetId("mine.role"))).SetId("mine"));
                bool day = started && !g.Over && g.Phase is "day" or "vote";
                return new List<UiNode> { B("ui ww" + (day ? " day" : ""), null, frame) };
            }

            // The line at the top: the time of day, the player's own card, the rules.
            protected override UiNode Top(bool score = true)
            {
                var top = B("ui-top", null, Back(), Tv());
                if (score)
                {
                    bool day = g.Phase is "day" or "vote";
                    top.Add(B("ui-score", null, Ic(day ? "sun" : "moon", day ? "ui-amber" : "ww-moon"), UiNode.T("", g.Phase switch
                    {
                        "reveal" => L("Dusk", "Вечер", "ערב"),
                        "night"  => L("Night", "Ночь", "לילה"),
                        "day"    => L("Day", "День", "יום"),
                        _        => L("The vote", "Голосование", "ההצבעה"),
                    })));
                }
                if (RoleSeen)
                {
                    var mine = Btn("ui-ibtn ui-mybtn", "", null).Toggles("mine");
                    mine.Text = null;
                    top.Add(mine.Add(Ic("id")));
                }
                var info = Btn("ui-ibtn", "", null).Toggles("info");
                info.Text = null;
                return top.Add(info.Add(Ic("help")));
            }

            protected override UiNode? LobbyOptions()
                => n < g.MinPlayers ? null
                    : Cards(BuildDeck(n), L($"The cards for {n} players · 3 go to the centre", $"Карты на {n} игроков · 3 уйдут в центр", $"הקלפים ל-{n} שחקנים · 3 הולכים למרכז"));

            // ---- the dealt card: closed until the player opens it ----
            private List<UiNode?> Secret()
                => new List<UiNode?>
                {
                    Top(false),
                    B("ui-secret", null, Locked("role"),
                        B("ui-center ui-role", null, RoleFacts().ToArray())
                            .Add(Btn("ui-btn primary narrow", L("I know my card", "Я запомнил карту", "זכרתי את הקלף"), nameof(OneNightWerewolfGameFlow.Ready)))).SetId("role"),
                };

            /// <summary>What the player is told in secret: the card they were dealt and what the night showed them. On the card screen, and on the "my card" sheet.</summary>
            private List<UiNode?> RoleFacts()
            {
                string role = g.Orig(me!);
                return new List<UiNode?>
                {
                    Card(role),
                    Label(TeamName(role)),
                    UiNode.T("ui-big " + Colour(role), RoleName(role)),
                    UiNode.T("ui-p", RoleText(role)),
                    Facts(me!),
                    UiNode.T("ww-note", L("This is the card you were dealt. If it is swapped in the night, you are on the side of the card that lies in front of you at dawn.",
                                          "Это карта, которую вам сдали. Если ночью её подменят, вы на стороне той карты, что лежит перед вами на рассвете.",
                                          "זה הקלף שחולק לך. אם יוחלף בלילה, אתה בצד של הקלף שמונח לפניך עם שחר.")),
                };
            }

            // ---- dusk: the others are still looking at their cards ----
            private List<UiNode?> Dusk()
            {
                int seen = occ.Count(x => g.Attr("ack:" + x) == "1");
                return new List<UiNode?>
                {
                    Top(),
                    Ring(id => Player(id, "", false, g.Attr("ack:" + id) == "1" ? Mark(true) : null),
                         B("ui-core", null, Ic("moon", "ww-coreic ww-moon"),
                             UiNode.T("ui-h2", L("Night is coming", "Близится ночь", "הלילה מתקרב")), UiNode.T("ui-num", $"{seen}/{n}"))),
                    B("ui-status", L("Waiting for everyone to look at their card.", "Ждём, пока все посмотрят свои карты.", "ממתינים שכולם יסתכלו בקלף שלהם.")),
                };
            }

            // ---- the night: one decision each, in secret. Who has decided is not shown, only how many. ----
            private List<UiNode?> NightScreen()
            {
                int asleep = occ.Count(g.HasActed);
                string progress = L($"Asleep: {asleep}/{n}", $"Уснули: {asleep}/{n}", $"נרדמו: {asleep}/{n}");
                var s = new List<UiNode?> { Top() };
                if (me == null || g.HasActed(me))
                {
                    s.Add(B("ui-center", null,
                        Ic("moon", "ui-seal ww-moon"),
                        UiNode.T("ui-h1", me == null ? L("Night", "Ночь", "לילה") : L("You are asleep", "Вы спите", "אתה ישן")),
                        UiNode.T("ui-p", L("Everyone acts in secret. Dawn comes when all are asleep.", "Каждый действует втайне. Рассвет наступит, когда все уснут.", "כל אחד פועל בסתר. השחר יעלה כשכולם יירדמו.")),
                        me == null ? null : Facts(me),
                        Label(progress)));
                    return s;
                }

                string role = g.Orig(me);
                var others = occ.Where(x => x != me).ToList();
                const string night = nameof(OneNightWerewolfGameFlow.Night);
                Dictionary<string, string> Act(string act) => new() { { "act", act } };
                UiNode Sleep(string text, bool primary = false) => Btn("ui-btn" + (primary ? " primary" : ""), text, night, Act("sleep"));
                UiNode People(Func<string, string> act)
                    => B("ui-voters", null, others.Select(x => (UiNode?)Player(x, "", false, null, night, Act(act(x)))).ToArray());
                UiNode CentreCards(string act)
                    => B("ww-centers", null, Centers.Select(c => (UiNode?)new UiNode { Type = "button", Class = "ww-back", Text = c[1..], Url = Art + "back.webp", Action = night, Args = Act(act + c) }).ToArray());
                string nothing = L("Nothing more to do tonight.", "Больше этой ночью делать нечего.", "אין עוד מה לעשות הלילה.");

                string title, text;
                var choice = new List<UiNode?>();
                switch (role)
                {
                    case WEREWOLF when occ.Count(x => g.Orig(x) == WEREWOLF) == 1:
                        title = L("Look at a card in the centre", "Посмотрите карту в центре", "הצץ בקלף במרכז");
                        text = L("You may look at one of the three.", "Можно посмотреть одну из трёх.", "אפשר להציץ באחד מהשלושה.");
                        choice.Add(CentreCards("peek:"));
                        choice.Add(Sleep(L("Look at nothing", "Не смотреть", "לא להציץ")));
                        break;
                    case SEER:
                        title = L("Look at a player's card", "Посмотрите карту игрока", "הצץ בקלף של שחקן");
                        text = L("Tap a player, or choose two cards in the centre.", "Нажмите на игрока или выберите две карты в центре.", "הקש על שחקן, או בחר שני קלפים במרכז.");
                        choice.Add(People(x => "seerp:" + x));
                        choice.Add(B("ui-row ww-pairs", null, new[] { "c1,c2", "c1,c3", "c2,c3" }.Select(p => (UiNode?)Btn("ww-opt",
                            L($"Centre {p[1]} + {p[4]}", $"Центр {p[1]} + {p[4]}", $"מרכז {p[1]} + {p[4]}"), night, Act("seerc:" + p))).ToArray()));
                        choice.Add(Sleep(L("Look at nothing", "Не смотреть", "לא להציץ")));
                        break;
                    case ROBBER:
                        title = L("Rob a player", "Ограбьте игрока", "שדוד שחקן");
                        text = L("Tap a player: you swap cards with them and look at your new card.", "Нажмите на игрока: вы обменяетесь картами и посмотрите свою новую карту.", "הקש על שחקן: תחליפו קלפים ותסתכל בקלף החדש שלך.");
                        choice.Add(People(x => "rob:" + x));
                        choice.Add(Sleep(L("Rob nobody", "Никого не грабить", "לא לשדוד")));
                        break;
                    case TROUBLEMAKER:
                        var picks = g.Csv("npick:" + me);
                        title = L("Swap two players' cards", "Поменяйте карты двух игроков", "החלף קלפים בין שני שחקנים");
                        text = L("Tap two other players. Nobody looks at the cards.", "Нажмите на двух других игроков. В карты никто не смотрит.", "הקש על שני שחקנים אחרים. אף אחד לא מסתכל בקלפים.");
                        choice.Add(B("ui-voters", null, others.Select(x => (UiNode?)Player(x, picks.Contains(x) ? "on" : "", false, picks.Contains(x) ? Mark(true) : null,
                            nameof(OneNightWerewolfGameFlow.Pick))).ToArray()));
                        choice.Add(picks.Count == 2
                            ? Btn("ui-btn primary", L("Swap their cards", "Поменять их карты", "החלף את הקלפים שלהם"), night, Act("tm:" + string.Join(",", picks)))
                            : Btn("ui-btn primary", L($"Still to choose: {2 - picks.Count}", $"Осталось выбрать: {2 - picks.Count}", $"נותרו לבחירה: {2 - picks.Count}"), null, null, true));
                        choice.Add(Sleep(L("Swap nobody", "Никого не менять", "לא להחליף")));
                        break;
                    case DRUNK:
                        title = L("Take a card from the centre", "Возьмите карту из центра", "קח קלף מהמרכז");
                        text = L("You must swap your card with one of them. You do not look at it.", "Вы обязаны поменять свою карту на одну из них. Смотреть в неё нельзя.", "עליך להחליף את הקלף שלך באחד מהם. לא מסתכלים בו.");
                        choice.Add(CentreCards("drunk:"));
                        break;
                    default:
                        (title, text) = role switch
                        {
                            WEREWOLF  => (L("The Werewolves know each other", "Оборотни знают друг друга", "אנשי הזאב מכירים זה את זה"), nothing),
                            MINION    => (L("You know the Werewolves", "Вы знаете оборотней", "אתה מכיר את אנשי הזאב"), L("They do not know you.", "Они вас не знают.", "הם לא מכירים אותך.")),
                            MASON     => (L("The Masons know each other", "Масоны знают друг друга", "הבונים החופשיים מכירים זה את זה"), nothing),
                            INSOMNIAC => (L("You will wake at dawn", "Вы проснётесь на рассвете", "תתעורר עם שחר"), L("Then you will see your card again.", "И снова увидите свою карту.", "ואז תראה שוב את הקלף שלך.")),
                            _         => (L("Nothing to do tonight", "Этой ночью делать нечего", "אין מה לעשות הלילה"), L("Your card sleeps through the night.", "Ваша карта спит всю ночь.", "הקלף שלך ישן כל הלילה.")),
                        };
                        choice.Add(Sleep(L("Go to sleep", "Уснуть", "ללכת לישון"), true));
                        break;
                }

                s.Add(B("ui-vote", null,
                    B("ww-you", null, Token(role), Label(L($"Your card: {RoleName(role)}", $"Ваша карта: {RoleName(role)}", $"הקלף שלך: {RoleName(role)}"))),
                    UiNode.T("ui-h2", title),
                    UiNode.T("ui-p", text),
                    Facts(me)));
                s.AddRange(choice);
                s.Add(UiNode.T("ui-foot-note", progress));
                return s;
            }

            // ---- the day: talk; then everyone says they are ready ----
            private List<UiNode?> DayScreen()
            {
                int ready = occ.Count(x => g.Attr("ready:" + x) == "1");
                var s = new List<UiNode?>
                {
                    Top(),
                    UiNode.T("ui-h1 ww-title", L("Find the Werewolf", "Найдите оборотня", "מצאו את איש הזאב")),
                    UiNode.T("ui-p", L("Talk: claim, bluff, accuse. Then everyone votes at once.", "Обсуждайте: заявляйте, блефуйте, обвиняйте. Потом все голосуют одновременно.", "דברו: הצהירו, בלפו, האשימו. אחר כך כולם מצביעים יחד.")),
                    Ring(id => Player(id, "", false, g.Attr("ready:" + id) == "1" ? Mark(true) : null),
                         B("ui-core", null,
                             B("ww-minis", null, Centers.Select(_ => (UiNode?)UiNode.Img("", Art + "back.webp")).ToArray()),
                             Label(L("The centre", "Центр", "המרכז")))),
                    Cards(g.Deck(), L("The cards of this game", "Карты этой игры", "הקלפים במשחק הזה")),
                };
                if (me == null || g.Attr("ready:" + me) == "1")
                    s.Add(B("ui-status", L($"Ready to vote: {ready}/{n}", $"Готовы голосовать: {ready}/{n}", $"מוכנים להצביע: {ready}/{n}")));
                else
                {
                    s.Add(UiNode.T("ui-foot-note", L("Your card and what you saw at night: the card button at the top.", "Ваша карта и то, что вы видели ночью, — под кнопкой с карточкой вверху.", "הקלף שלך ומה שראית בלילה: כפתור הכרטיס למעלה.")));
                    s.Add(Btn("ui-btn primary", L("Ready to vote", "Готов голосовать", "מוכן להצביע"), nameof(OneNightWerewolfGameFlow.DayReady)));
                }
                return s;
            }

            // ---- the vote: a tap on a player; it can be changed until the last vote is in ----
            private List<UiNode?> VoteScreen()
            {
                int voted = occ.Count(x => g.Attr("vote:" + x) != "");
                string mine = me == null ? "" : g.Attr("vote:" + me);
                return new List<UiNode?>
                {
                    Top(),
                    UiNode.T("ui-h1 ww-title", L("Who dies?", "Кто умрёт?", "מי ימות?")),
                    UiNode.T("ui-p", L("Whoever gets the most votes dies, if it is at least two. Tied players all die.",
                                       "Умирает тот, кто набрал больше всех голосов, если их хотя бы два. При равенстве умирают все, кто набрал поровну.",
                                       "מי שקיבל הכי הרבה קולות מת, אם קיבל לפחות שניים. בתיקו מתים כל המובילים.")),
                    Ring(id => Player(id, id == mine ? "aim" : "", false, null, me != null && id != me ? nameof(OneNightWerewolfGameFlow.Vote) : null),
                         B("ui-core", null, UiNode.T("ui-h2", L("Voted", "Голоса", "הצביעו")), UiNode.T("ui-num", $"{voted}/{n}"))),
                    me == null ? null : UiNode.T("ui-foot-note", mine == ""
                        ? L("Tap a player. The votes are opened together.", "Нажмите на игрока. Голоса вскрываются одновременно.", "הקש על שחקן. הקולות נחשפים יחד.")
                        : L("Tap another player to change your vote. The votes are opened together.", "Нажмите на другого игрока, чтобы изменить голос. Голоса вскрываются одновременно.", "הקש על שחקן אחר כדי לשנות את ההצבעה. הקולות נחשפים יחד.")),
                };
            }

            // ---- the end: who won, every card as it lies, and every vote ----
            private List<UiNode?> OverScreen(End e)
            {
                var (head, detail) = g.Result(lang);
                string colour = e.village ? "ui-teal" : e.wolves || e.minion ? "ui-red" : "ui-amber";
                var killed = occ.Where(e.deaths.Contains).Select(Name).ToList();

                var dossier = B("ui-dossier", null, Rule(L("The truth of the night", "Правда этой ночи", "האמת של הלילה")));
                foreach (var id in occ)
                {
                    string cur = g.Cur(id), orig = g.Orig(id), vote = g.Attr("vote:" + id);
                    dossier.Add(B("ww-file" + (e.deaths.Contains(id) ? " dead" : ""), null,
                        Token(cur),
                        B("ww-file-t", null,
                            B("ww-file-n", null,
                                UiNode.T("ui-seat-n", Name(id)),
                                id == me ? UiNode.T("ui-tag dim", L("You", "Вы", "אתה")) : null,
                                e.deaths.Contains(id) ? Ic("skull", "ui-red") : null,
                                e.winners.Contains(id) ? Ic("cup", "ui-amber") : null),
                            UiNode.T("ww-sub", orig == cur ? RoleName(cur)
                                : L($"{RoleName(cur)} · was dealt {RoleName(orig)}", $"{RoleName(cur)} · при раздаче: {RoleName(orig)}", $"{RoleName(cur)} · חולק: {RoleName(orig)}")),
                            vote == "" ? null : UiNode.T("ww-sub dim", L($"voted for {Name(vote)}", $"голос против: {Name(vote)}", $"הצבעה נגד: {Name(vote)}")))));
                }
                dossier.Add(Rule(L("In the centre", "В центре", "במרכז")),
                    B("ui-row", null, Centers.Select(c => (UiNode?)B("ww-role", null, Token(g.Cur(c)), UiNode.T("ww-role-n", RoleName(g.Cur(c))))).ToArray()));
                var night = NightLog();
                if (night.Count > 0)
                {
                    dossier.Add(Rule(L("The night, step by step", "Ночь по шагам", "הלילה, צעד אחר צעד")));
                    foreach (var x in night) dossier.Add(x);
                }

                return new List<UiNode?>
                {
                    Top(false),
                    B("ui-center", null,
                        Ic(e.tannerDied ? "skull" : e.village ? "sun" : "moon", "ui-seal " + colour),
                        Label(killed.Count == 0 ? L("Nobody died", "Никто не умер", "אף אחד לא מת")
                            : (killed.Count == 1 ? L("Killed: ", "Жертва: ", "קורבן: ") : L("Killed: ", "Жертвы: ", "קורבנות: ")) + string.Join(", ", killed)),
                        UiNode.T("ui-big " + colour, head),
                        UiNode.T("ui-p", detail),
                        me == null ? null : UiNode.T("ui-h2 " + (e.winners.Contains(me) ? "ui-amber" : "ui-mute"),
                            e.winners.Contains(me) ? L("You win", "Вы победили", "ניצחת") : L("You lose", "Вы проиграли", "הפסדת")),
                        null),
                    dossier,   // beside the result on a wide screen (TableUi.Columns), after it on a narrow one
                    B("ui-stack", null,
                        host ? Btn("ui-btn primary narrow", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                        Btn("ui-btn narrow", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back")),
                };
            }

            // ---- the end: what every card did at night, in the order they woke ----
            private List<UiNode> NightLog()
            {
                var list = new List<UiNode>();
                foreach (var id in occ.OrderBy(x => Array.IndexOf(WakeOrder, g.Orig(x))))
                    foreach (var line in g.Info(id))
                        list.Add(B("ww-fact", null, Token(g.Orig(id)),
                            B("", null, UiNode.T("ui-seat-n", Name(id) + " · " + RoleName(g.Orig(id))), UiNode.T("ww-sub", NightText(line)))));
                return list;
            }

            // One line of what a seat was shown at night, told about that seat to everyone.
            private string NightText(string line)
            {
                var f = line.Split('|');
                string Who(string csv) => string.Join(", ", csv.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Name));
                return f[0] switch
                {
                    "pack" => f[1] == "" ? L("Was the only Werewolf.", "Единственный оборотень.", "איש הזאב היחיד.")
                                         : L($"Saw the other Werewolf: {Who(f[1])}.", $"Увидел второго оборотня: {Who(f[1])}.", $"ראה את איש הזאב השני: {Who(f[1])}."),
                    "wolves" => f[1] == "" ? L("Saw that no player is a Werewolf.", "Увидел, что среди игроков нет оборотней.", "ראה שאין איש זאב בין השחקנים.")
                                           : L($"Saw the Werewolves: {Who(f[1])}.", $"Увидел оборотней: {Who(f[1])}.", $"ראה את אנשי הזאב: {Who(f[1])}."),
                    "mason" => f[1] == "" ? L("Was the only Mason.", "Единственный масон.", "הבונה החופשי היחיד.")
                                          : L($"Saw the other Mason: {Who(f[1])}.", $"Увидел второго масона: {Who(f[1])}.", $"ראה את הבונה החופשי השני: {Who(f[1])}."),
                    "peek" => L($"Looked at centre card {f[1][1..]}: {RoleName(f[2])}.", $"Посмотрел карту {f[1][1..]} в центре: {RoleName(f[2])}.", $"הציץ בקלף {f[1][1..]} במרכז: {RoleName(f[2])}."),
                    "seerp" => L($"Looked at the card of {Name(f[1])}: {RoleName(f[2])}.", $"Посмотрел карту игрока {Name(f[1])}: {RoleName(f[2])}.", $"הציץ בקלף של {Name(f[1])}: {RoleName(f[2])}."),
                    "rob" => L($"Robbed {Name(f[1])} and got {RoleName(f[2])}.", $"Ограбил игрока {Name(f[1])} и получил: {RoleName(f[2])}.", $"שדד את {Name(f[1])} וקיבל: {RoleName(f[2])}."),
                    "tm" => L($"Swapped the cards of {Name(f[1])} and {Name(f[2])}.", $"Поменял местами карты игроков {Name(f[1])} и {Name(f[2])}.", $"החליף בין הקלפים של {Name(f[1])} ושל {Name(f[2])}."),
                    "drunk" => L($"Took centre card {f[1][1..]} without looking at it.", $"Взял карту {f[1][1..]} из центра, не глядя.", $"לקח את קלף {f[1][1..]} מהמרכז בלי להסתכל."),
                    _ => L($"Woke at dawn as {RoleName(f[1])}.", $"На рассвете его карта: {RoleName(f[1])}.", $"עם שחר הקלף שלו: {RoleName(f[1])}."),
                };
            }

            // ---- the rules: a sheet over the screen ----
            private UiNode Rules()
            {
                UiNode Side(string icon, string colour, string name, string text)
                    => B("ui-side-card " + colour, null, Ic(icon), new UiNode { Type = "text", Text = name, Class = "ui-side-n" }, UiNode.T("ui-t", text));
                UiNode Step(int i, string name, string text)
                    => B("ui-step", null, UiNode.T("ui-step-n", i.ToString()), B("", null, UiNode.T("ui-step-h", name), UiNode.T("ui-t", text)));
                var deck = started ? g.Deck() : BuildDeck(Math.Max(g.MinPlayers, n));

                var sheet = B("ui-sheet", null,
                    Close("info"),
                    Label(L("How to play", "Как играть", "איך משחקים")),
                    UiNode.T("ui-h1", L("One Night Werewolf", "Одна ночь: Оборотень", "לילה אחד: איש זאב")),
                    UiNode.T("ui-t ui-mute", L(
                        "A game of bluff for 3 to 10 players that lasts one night and one day. Everyone gets a card in secret, and three more lie face down in the centre. At night some cards look at others or swap them, so by morning you may not be who you were.",
                        "Игра на блеф для 3–10 игроков: одна ночь и один день. Каждый тайно получает карту, ещё три лежат в центре рубашкой вверх. Ночью одни карты подсматривают, другие меняются местами, и к утру вы можете оказаться не тем, кем были.",
                        "משחק בלוף ל-3 עד 10 שחקנים, שנמשך לילה אחד ויום אחד. כל אחד מקבל קלף בסתר, ועוד שלושה מונחים הפוכים במרכז. בלילה חלק מהקלפים מציצים באחרים או מחליפים ביניהם, כך שעד הבוקר ייתכן שכבר אינך מי שהיית.")),
                    B("ui-sides", null,
                        Side("sun", "ui-teal", L("The Village", "Деревня", "הכפר"), L(
                            "Wins if at least one Werewolf dies. If no player is a Werewolf, it wins only if nobody dies.",
                            "Побеждает, если умирает хотя бы один оборотень. Если оборотней среди игроков нет, то только если никто не умер.",
                            "מנצח אם לפחות איש זאב אחד מת. אם אין איש זאב בין השחקנים, רק אם אף אחד לא מת.")),
                        Side("moon", "ui-red", L("The Werewolves", "Оборотни", "אנשי הזאב"), L(
                            "Win if no Werewolf dies. The Minion wins with them, even dead.",
                            "Побеждают, если ни один оборотень не умер. Приспешник побеждает вместе с ними, даже мёртвый.",
                            "מנצחים אם אף איש זאב לא מת. המשרת מנצח איתם, גם אם מת."))),
                    Rule(L("One night, one day, one vote", "Одна ночь, один день, одно голосование", "לילה אחד, יום אחד, הצבעה אחת")),
                    Step(1, L("The night", "Ночь", "הלילה"), L(
                        "Everyone looks at their card and does what it allows, all at once and in secret. The cards act in a fixed order: Werewolves, Minion, Masons, Seer, Robber, Troublemaker, Drunk, Insomniac.",
                        "Каждый смотрит свою карту и делает то, что она позволяет, — все одновременно и втайне. Карты срабатывают в строгом порядке: оборотни, приспешник, масоны, провидица, грабитель, смутьян, пьяница, бессонница.",
                        "כל אחד מסתכל בקלף שלו ועושה מה שהוא מאפשר, כולם יחד ובסתר. הקלפים פועלים בסדר קבוע: אנשי זאב, משרת, בונים חופשיים, חוזה, שודד, עושה צרות, שיכור, נדודי שינה.")),
                    Step(2, L("The day", "День", "היום"), L(
                        "Talk. Say who you are, or lie. Work out who is a Werewolf now: you are on the side of the card that lies in front of you, even if you never saw it.",
                        "Обсуждайте. Говорите, кто вы, или лгите. Вычислите, кто оборотень сейчас: вы на стороне той карты, что лежит перед вами, даже если вы её не видели.",
                        "דברו. אמרו מי אתם, או שקרו. גלו מי איש זאב עכשיו: אתה בצד של הקלף שמונח לפניך, גם אם לא ראית אותו.")),
                    Step(3, L("The vote", "Голосование", "ההצבעה"), L(
                        "Everyone votes at once. The player with the most votes dies if they have at least two; tied players all die. Then every card is turned over.",
                        "Все голосуют одновременно. Умирает набравший больше всех голосов, если их хотя бы два; при равенстве умирают все, кто набрал поровну. Затем все карты открываются.",
                        "כולם מצביעים יחד. מי שקיבל הכי הרבה קולות מת, אם קיבל לפחות שניים; בתיקו מתים כל המובילים. אחר כך כל הקלפים נחשפים.")),
                    Rule(L("The cards of this game", "Карты этой игры", "הקלפים במשחק הזה")));
                foreach (var r in WakeOrder.Where(deck.Contains))
                {
                    int c = deck.Count(x => x == r);
                    sheet.Add(B("ww-rolecard", null, Token(r), B("", null,
                        UiNode.T("ui-step-h", RoleName(r) + (c > 1 ? " ×" + c : "")),
                        UiNode.T("ui-t", TeamName(r) + ". " + RoleText(r)))));
                }
                return B("ui-pop", null, sheet).SetId("info");
            }
        }
    }
}
