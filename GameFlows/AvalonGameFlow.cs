using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using MG.Server.Controllers;
using MG.Server.Entities;
using MG.Server.Services;

namespace MG.Server.GameFlows
{
    // Avalon — The Resistance at King Arthur's court, with characters who know things.
    //
    // The rules of teams, votes and quests are The Resistance's (ResistanceGameFlow), and so is
    // the state: role:<seat> stays "resistance" (Good) or "spy" (Evil). On top of it:
    //   char:<seat>   the character: merlin, assassin, percival, morgana, mordred, oberon,
    //                 servant (Good, no power), minion (Evil, no power)
    //   opt:<name>    what the host switched on in the waiting room: percival, morgana, mordred,
    //                 oberon, lady. Merlin and the Assassin are always in.
    //   Phase "assassin": three quests succeeded, and the Assassin names Merlin - Evil's last chance.
    //   Phases "lady" / "ladySeen": after quests 2, 3 and 4 the holder of the Lady of the Lake
    //                 looks at one player's loyalty; the token then passes to that player.
    //   know:<seat>   what the Lady showed that seat ("<seat>=1" Evil / "=0" Good, comma separated).
    public class AvalonGameFlow : ResistanceGameFlow
    {
        public AvalonGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.AVALON;
        }

        public override string? Css => "avalon/ui.css";
        protected override string[] SeatSecretKeys => new[] { "role:", "mcard:", "char:", "know:" };

        // ============================ the host's options ============================
        protected static readonly string[] Options = { "percival", "morgana", "mordred", "oberon", "lady" };
        protected static readonly string[] EvilOptions = { "morgana", "mordred", "oberon" };
        protected bool Opt(string name) => Attr("opt:" + name) == "1";
        /// <summary>Evil characters the options ask for; the Assassin is always one of them.</summary>
        protected int EvilChosen => 1 + EvilOptions.Count(Opt);

        public override bool SetOption(string? userId, string name, string value)
        {
            if (userId == null || userId != GameData.CreatorId || !Options.Contains(name)) return false;
            if (GameData.GameStatus == GameStatusEnum.PLAY) return false;
            bool on = value == "1";
            Set(name, on);
            if (name == "morgana" && on) Set("percival", true);      // Morgana is there to confuse Percival
            if (name == "percival" && !on) Set("morgana", false);
            return true;
        }
        private void Set(string name, bool on)
        {
            if (on) GameData.Attributes["opt:" + name] = "1"; else GameData.Attributes.Remove("opt:" + name);
        }

        // ============================ characters and what they know ============================
        protected string Char(string id) => GameData.Attributes.GetValueOrDefault("char:" + id, IsSpy(id) ? "minion" : "servant");

        protected override void AfterRolesDealt(List<string> seats, Random rnd)
        {
            var evil = seats.Where(IsSpy).OrderBy(_ => rnd.Next()).ToList();
            var good = seats.Where(s => !IsSpy(s)).OrderBy(_ => rnd.Next()).ToList();
            var evilChars = new List<string> { "assassin" }.Concat(EvilOptions.Where(Opt)).ToList();
            var goodChars = new List<string> { "merlin" }.Concat(Opt("percival") ? new[] { "percival" } : Array.Empty<string>()).ToList();
            for (int i = 0; i < evil.Count; i++) GameData.Attributes["char:" + evil[i]] = i < evilChars.Count ? evilChars[i] : "minion";
            for (int i = 0; i < good.Count; i++) GameData.Attributes["char:" + good[i]] = i < goodChars.Count ? goodChars[i] : "servant";

            if (Opt("lady"))
            {
                // The Lady of the Lake starts with the player on the Leader's right.
                var occ = Occupied();
                GameData.Attributes["lady"] = occ[(occ.IndexOf(Leader) - 1 + occ.Count) % occ.Count];
                GameData.Attributes["ladyUsed"] = "";
            }
        }

        /// <summary>What one seat was shown about another at the start: "evil", "merlin?" (Merlin or Morgana), or "".</summary>
        protected string Sees(string viewer, string other)
        {
            if (viewer == other) return "";
            string mine = Char(viewer), theirs = Char(other);
            if (mine == "merlin" && IsSpy(other) && theirs != "mordred") return "evil";
            if (IsSpy(viewer) && mine != "oberon" && IsSpy(other) && theirs != "oberon") return "evil";
            if (mine == "percival" && (theirs == "merlin" || theirs == "morgana")) return "merlin?";
            return "";
        }

        /// <summary>What the Lady of the Lake has shown this seat: (player, is Evil).</summary>
        protected List<(string id, bool evil)> LadyShowed(string viewer)
            => Attr("know:" + viewer).Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Split('=')).Select(x => (x[0], x[1] == "1")).ToList();

        // ============================ the end: Evil's last chance ============================
        protected override void EndWith(string winnerRole, string reason)
        {
            // Three successful quests do not end it: the Assassin may still name Merlin.
            if (winnerRole == "resistance" && reason == "missions") { GameData.Attributes["phase"] = "assassin"; return; }
            base.EndWith(winnerRole, reason);
        }

        private void DoAssassinate(string id, string target)
        {
            if (Phase != "assassin" || Char(id) != "assassin" || !IsOccupied(target) || target == id) return;
            GameData.Attributes["aim"] = target;
            if (Char(target) == "merlin") base.EndWith("spy", "merlin");
            else base.EndWith("resistance", "missions");
        }

        public override string ResultText(string lang)
        {
            if (!GameData.Attributes.ContainsKey("over")) return "";
            if (Attr("winnerRole") != "spy")
                return T(lang, "Good wins — Merlin stayed hidden", "Добро победило — Мерлин не раскрыт", "הטוב ניצח — מרלין נשאר חסוי");
            return Attr("winReason") switch
            {
                "merlin" => T(lang, "Evil wins — Merlin was assassinated", "Зло победило — Мерлин убит", "הרשע ניצח — מרלין חוסל"),
                "rejects" => T(lang, "Evil wins — 5 rejected teams", "Зло победило — 5 отклонённых команд", "הרשע ניצח — 5 צוותים נדחו"),
                _ => T(lang, "Evil wins — 3 failed quests", "Зло победило — 3 проваленных квеста", "הרשע ניצח — 3 מסעות נכשלו"),
            };
        }

        // ============================ the Lady of the Lake ============================
        protected override void AfterMissionResult()
        {
            int quest = MissionNum;                       // the one that has just been resolved
            base.AfterMissionResult();
            if (Phase == "team" && Opt("lady") && quest >= 2 && quest <= 4) GameData.Attributes["phase"] = "lady";
        }

        /// <summary>The Lady cannot be used on her holder, nor on anyone who has already used her.</summary>
        protected bool LadyCanLook(string target)
            => IsOccupied(target) && target != Attr("lady") && !Attr("ladyUsed").Split(',').Contains(target);

        private void DoLadyLook(string id, string target)
        {
            if (Phase != "lady" || id != Attr("lady") || !LadyCanLook(target)) return;
            var seen = Attr("know:" + id);
            GameData.Attributes["know:" + id] = (seen == "" ? "" : seen + ",") + target + "=" + (IsSpy(target) ? "1" : "0");
            GameData.Attributes["ladyTarget"] = target;
            GameData.Attributes["phase"] = "ladySeen";
        }

        private void DoLadyDone(string id)
        {
            if (Phase != "ladySeen" || id != Attr("lady")) return;
            GameData.Attributes["ladyUsed"] = string.Join(",", Attr("ladyUsed").Split(',', StringSplitOptions.RemoveEmptyEntries).Append(id));
            GameData.Attributes["lady"] = Attr("ladyTarget");
            GameData.Attributes.Remove("ladyTarget");
            GameData.Attributes["phase"] = "team";
        }

        // ============================ player actions ============================
        [GameAction] public async Task Aim(ExecuteActionData d)
        {
            var target = Arg(d, "seat");
            if (Phase == "assassin" && Char(d.Player!.Id) == "assassin" && IsOccupied(target) && target != d.Player.Id)
                GameData.Attributes["aim"] = target;
            await Task.CompletedTask;
        }
        [GameAction] public async Task Assassinate(ExecuteActionData d) { DoAssassinate(d.Player!.Id, Attr("aim")); await Task.CompletedTask; }
        [GameAction] public async Task LadyLook(ExecuteActionData d)    { DoLadyLook(d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }
        [GameAction] public async Task LadyDone(ExecuteActionData d)    { DoLadyDone(d.Player!.Id); await Task.CompletedTask; }

        // ============================ AI ============================
        public override bool IsAITurn(PlayerData player) => Phase switch
        {
            "assassin" => Char(player.Id) == "assassin",
            "lady" or "ladySeen" => player.Id == Attr("lady"),
            _ => base.IsAITurn(player),
        };

        protected override Func<Task<object?>>? PrepareAI(PlayerData player)
        {
            string phase = Phase;
            if (phase != "assassin" && phase != "lady") return base.PrepareAI(player);
            if (!IsAITurn(player)) return null;

            var id = player.Id;
            string moment = Moment();
            string? brief = null; object? schema = null;
            if (Llm.On)
            {
                var letters = Occupied().Where(x => x != id && (phase == "assassin" || LadyCanLook(x))).Select(Letter).ToArray();
                brief = Brief(id) + "\n\n" + (phase == "assassin"
                    ? "Three quests have succeeded. You are the Assassin: name the one player you believe is Merlin. Merlin knew who was Evil from the start - "
                      + "look for the Good player whose votes and teams were too well informed. "
                    : "You hold the Lady of the Lake. Choose one player whose true loyalty you will learn in secret; the token then passes to that player. ")
                    + "Answer as JSON: {\"why\": one short sentence, \"target\": the letter of the player}.";
                schema = Schema("target", new { type = "string", @enum = letters });
            }
            int pause = Random.Shared.Next(1500, 3500);
            return async () =>
            {
                var clock = Stopwatch.StartNew();
                JsonElement? answer = brief == null ? null : await Llm.Ask(AiTask + "." + phase, AiRules, brief, schema!);
                if (clock.ElapsedMilliseconds < pause) await Task.Delay(pause - (int)clock.ElapsedMilliseconds);
                return new Thought(moment, answer);
            };
        }

        protected override async Task<bool> PlayAI(PlayerData player, Random rnd, object? thought)
        {
            string phase = Phase;
            if (phase != "assassin" && phase != "lady" && phase != "ladySeen") return await base.PlayAI(player, rnd, thought);
            if (!IsAITurn(player)) return false;

            var id = player.Id;
            if (phase == "ladySeen") { DoLadyDone(id); return true; }

            var occ = Occupied();
            string? letter = thought is Thought t && t.moment == Moment() ? Word(t.answer, "target") : null;
            int at = letter is { Length: 1 } ? letter[0] - 'A' : -1;
            string? named = at >= 0 && at < occ.Count ? occ[at] : null;
            // Without a usable answer: anyone it may choose - for the Assassin, never a known ally.
            var pool = phase == "assassin" ? occ.Where(x => x != id && Sees(id, x) != "evil").ToList() : occ.Where(LadyCanLook).ToList();
            string target = named != null && pool.Contains(named) ? named : pool[rnd.Next(pool.Count)];
            if (phase == "assassin") DoAssassinate(id, target); else DoLadyLook(id, target);
            return true;
        }

        // ---- what the model is told ----
        protected override string AiTask => "avalon";
        protected override string AiRules =>
            "You are one of the players in a game of Avalon (The Resistance: Avalon), a hidden-role board game. You play to win for your own side.\n"
          + "The game: some players are secretly Evil (Minions of Mordred), the rest are Good (Loyal Servants of Arthur). "
          + "There are up to five quests (also called missions). Each round the leader proposes a team of the required size, then everyone votes on it at once: "
          + "a strict majority approves it, otherwise the lead passes to the next player. Five rejected teams in a row and Evil wins.\n"
          + "An approved team plays cards in secret: a Good player always plays success, an Evil player chooses success or fail "
          + "(in your answers the fail card is called \"sabotage\"). One fail card fails the quest (where stated, two are needed). Three failed quests: Evil wins.\n"
          + "Three successful quests do not win yet: the Assassin then names one player as Merlin, and if that is right, Evil wins after all.\n"
          + "Characters: Merlin (Good) knows who is Evil. Percival (Good) knows who Merlin is. Morgana (Evil) looks like Merlin to Percival. "
          + "Mordred (Evil) is hidden from Merlin. Oberon (Evil) does not know the other Evil players, and they do not know him. Only some of them are in a given game.\n"
          + "Play like a strong human player. If you are Good: work out who is Evil from the public record and keep them off quests; a team that needs a fifth vote in a row must not be rejected. "
          + "If you are Merlin: steer Good with what you know, but never so openly that the Assassin can tell it is you. "
          + "If you are Evil: propose and vote as a Good player plausibly would, get Evil onto quests, fail quests unless there is a clear reason not to "
          + "(two fail cards on one quest give both away; when Good already has two quests you must fail), and watch for who behaves like Merlin.\n"
          + "Answer with JSON only.";

        private static string EnglishName(string c) => c switch
        {
            "merlin" => "Merlin", "assassin" => "the Assassin", "percival" => "Percival", "morgana" => "Morgana",
            "mordred" => "Mordred", "oberon" => "Oberon", "minion" => "a Minion of Mordred (no special power)",
            _ => "a Loyal Servant of Arthur (no special power)",
        };

        protected override string RoleBrief(string id)
        {
            var occ = Occupied();
            string c = Char(id);
            string List(string what) => string.Join(", ", occ.Where(x => Sees(id, x) == what).Select(Letter));
            var s = $"You are {Letter(id)}. Your side: {(IsSpy(id) ? "EVIL" : "GOOD")}. Your character: {EnglishName(c)}. ";
            s += "Characters in this game: Merlin, the Assassin" + string.Concat(new[] { "percival", "morgana", "mordred", "oberon" }.Where(Opt).Select(o => ", " + EnglishName(o))) + ". ";
            if (c == "merlin")
                s += $"You know these players are Evil: {List("evil")}" + (Opt("mordred") ? " (Mordred is Evil too, and hidden from you)" : "") + ".";
            else if (c == "percival")
                s += $"You were shown: {List("merlin?")}. " + (Opt("morgana") ? "One of them is Merlin and the other is Morgana (Evil); you do not know which is which." : "That is Merlin.");
            else if (c == "oberon")
                s += "You do not know who the other Evil players are, and they do not know you.";
            else if (IsSpy(id))
                s += $"The Evil players you know: {List("evil")}" + (Opt("oberon") ? " (Oberon is Evil too, and unknown to you)" : "") + ". Everyone else you take for Good.";
            else
                s += $"{SpyCount(occ.Count)} of the other players are Evil; you do not know which.";
            var lady = LadyShowed(id);
            if (lady.Count > 0)
                s += " The Lady of the Lake showed you for certain: " + string.Join("; ", lady.Select(x => Letter(x.id) + " is " + (x.evil ? "Evil" : "Good"))) + ".";
            if (Opt("lady"))
                s += $" The Lady of the Lake token is with {Letter(Attr("lady"))}.";
            return s;
        }

        // =====================================================================================
        // THE SCREEN: The Resistance's, in Avalon's words, with the characters and the two phases
        // of its own. Classes: GameContent/games/avalon/ui.css (on top of the Resistance's).
        // =====================================================================================
        protected override Ui NewUi(string? userId, string lang) => new AvalonUi(this, userId, lang);

        protected class AvalonUi : Ui
        {
            private readonly AvalonGameFlow a;
            public AvalonUi(AvalonGameFlow flow, string? userId, string lang) : base(flow, userId, lang) { a = flow; }

            protected override string RootClass => "rs av";
            protected override string MissionName(int m) => L($"Quest {m}", $"Квест {m}", $"מסע {m}");
            protected override string SabotageCount(int fails) => L($"Fail cards played: {fails}", $"Сыграно карт провала: {fails}", $"קלפי כישלון ששוחקו: {fails}");
            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Gather the Round Table", "Соберите Круглый стол", "כנסו את השולחן העגול"),
                "tapHint"    => L("Tap a finished quest to review the team & vote", "Нажмите на завершённый квест, чтобы увидеть команду и голоса", "הקש על מסע שהסתיים כדי לראות את הצוות וההצבעה"),
                "tapHint2"   => L("Tap a quest to review the team & vote", "Нажмите на квест, чтобы увидеть команду и голоса", "הקש על מסע כדי לראות את הצוות וההצבעה"),
                "missions"   => L("Quests", "Квесты", "מסעות"),
                "goesOn"     => L("The team sets out on the quest.", "Команда отправляется в квест.", "הצוות יוצא למסע."),
                "onMission"  => L("You are on the quest", "Вы в квесте", "אתה במסע"),
                "cardHelp"   => L("Only Evil can choose Fail. Your choice stays secret.", "Провал могут выбрать только силы Зла. Ваш выбор останется в тайне.", "רק הרשע יכול לבחור כישלון. הבחירה שלך נשארת סודית."),
                "sabotage"   => L("Fail", "Провал", "כישלון"),
                "offText"    => L("You are not on this quest. The team secretly plays cards to decide its outcome.", "Вы не участвуете в этом квесте. Команда тайно разыгрывает карты и решает его исход.", "לא נבחרת למסע הזה. חברי הצוות משחקים קלפים בסתר וקובעים את התוצאה."),
                "outcomeOk"  => L("Success", "Квест выполнен", "הצליח"),
                "outcomeBad" => L("Failed", "Квест провален", "נכשל"),
                "waitRoles"  => L("Waiting for everyone to look at their role.", "Ждём, пока все посмотрят свои роли.", "ממתינים שכולם יראו את התפקיד שלהם."),
                "begin"      => L("Begin the game", "Начать игру", "התחל משחק"),
                "eyesOnly"   => L("For your eyes only · {0}", "Только для вас · {0}", "לעיניך בלבד · {0}"),
                "classified" => L("Your character is secret", "Ваш персонаж скрыт", "הדמות שלך סודית"),
                "trackLetter" => "Q",
                _ => base.Tx(key),
            };

            // ---- characters, in words ----
            private string CharName(string c) => c switch
            {
                "merlin" => L("Merlin", "Мерлин", "מרלין"),
                "assassin" => L("The Assassin", "Убийца", "המתנקש"),
                "percival" => L("Percival", "Персиваль", "פרסיבל"),
                "morgana" => L("Morgana", "Моргана", "מורגנה"),
                "mordred" => L("Mordred", "Мордред", "מורדרד"),
                "oberon" => L("Oberon", "Оберон", "אוברון"),
                "minion" => L("Minion of Mordred", "Приспешник Мордреда", "משרת של מורדרד"),
                "lady" => L("Lady of the Lake", "Владычица Озера", "גבירת האגם"),
                _ => L("Loyal Servant of Arthur", "Верный слуга Артура", "משרת נאמן של ארתור"),
            };
            private string CharText(string c) => c switch
            {
                "merlin" => L("You know the agents of Evil. Guide Good without being found out: if three quests succeed, the Assassin may name you and win the game for Evil.",
                              "Вы знаете агентов Зла. Направляйте Добро, но не выдайте себя: если три квеста удадутся, Убийца может назвать вас и принести победу Злу.",
                              "אתה יודע מי סוכני הרשע. כוון את הטובים בלי להיחשף: אם שלושה מסעות יצליחו, המתנקש יכול לנקוב בשמך ולהביא ניצחון לרשע."),
                "assassin" => L("You are Evil. If three quests succeed you get one last chance: name Merlin, and Evil wins.",
                                "Вы на стороне Зла. Если три квеста удадутся, у вас будет последний шанс: назовите Мерлина — и Зло победит.",
                                "אתה בצד הרשע. אם שלושה מסעות יצליחו, יש לך הזדמנות אחרונה: נקוב בשמו של מרלין והרשע מנצח."),
                "percival" => L("You know who Merlin is. Protect him: draw the Assassin's eye away.",
                                "Вы знаете, кто Мерлин. Защищайте его: отвлекайте внимание Убийцы.",
                                "אתה יודע מי מרלין. הגן עליו והסט ממנו את עיני המתנקש."),
                "morgana" => L("You are Evil, and to Percival you look like Merlin.", "Вы на стороне Зла, а Персивалю кажетесь Мерлином.", "אתה בצד הרשע, ובעיני פרסיבל אתה נראה כמו מרלין."),
                "mordred" => L("You are Evil, and Merlin does not know it.", "Вы на стороне Зла, и Мерлин об этом не знает.", "אתה בצד הרשע, ומרלין אינו יודע זאת."),
                "oberon" => L("You are Evil, but you do not know the others and they do not know you.", "Вы на стороне Зла, но не знаете остальных, а они не знают вас.", "אתה בצד הרשע, אבל אינך מכיר את האחרים והם אינם מכירים אותך."),
                "minion" => L("You are Evil. Fail quests without being caught, and help find Merlin.", "Вы на стороне Зла. Проваливайте квесты, не выдавая себя, и помогите найти Мерлина.", "אתה בצד הרשע. הכשל מסעות בלי להיתפס, ועזור למצוא את מרלין."),
                "lady" => L("After quests 2, 3 and 4 the holder secretly looks at one player's true loyalty, and the token passes to that player.",
                            "После 2-го, 3-го и 4-го квеста её владелец тайно узнаёт сторону одного игрока, и жетон переходит к этому игроку.",
                            "אחרי המסעות 2, 3 ו-4 המחזיק בה בודק בסתר את הנאמנות של שחקן אחד, והאסימון עובר לאותו שחקן."),
                _ => L("You are Good. Find the agents of Evil by their votes and quests. Three successful quests win, if Merlin stays hidden.",
                       "Вы на стороне Добра. Вычислите агентов Зла по голосам и квестам. Три успешных квеста приносят победу, если Мерлин останется нераскрытым.",
                       "אתה בצד הטוב. זהה את סוכני הרשע לפי ההצבעות והמסעות. שלושה מסעות מוצלחים מביאים ניצחון, אם מרלין נשאר חסוי."),
            };
            private string Side(bool evil) => evil ? L("Evil", "Зло", "רשע") : L("Good", "Добро", "טוב");

            // What this viewer knows about the others: shown on the role card and on the role sheet.
            private List<UiNode?> Known()
            {
                var k = new List<UiNode?>();
                if (me == null) return k;
                var evil = occ.Where(x => a.Sees(me, x) == "evil").ToList();
                var merlin = occ.Where(x => a.Sees(me, x) == "merlin?").ToList();
                if (evil.Count > 0)
                    k.Add(B("rs-know", null, Label(L("Agents of Evil you know", "Известные вам агенты Зла", "סוכני הרשע שידועים לך")),
                        B("rs-mates", null, evil.Select(x => (UiNode?)Player(x)).ToArray())));
                if (merlin.Count > 0)
                    k.Add(B("rs-know good", null, Label(merlin.Count > 1
                            ? L("One is Merlin, the other Morgana", "Один из них — Мерлин, другой — Моргана", "אחד מהם מרלין, והשני מורגנה")
                            : L("This is Merlin", "Это Мерлин", "זה מרלין")),
                        B("rs-mates", null, merlin.Select(x => (UiNode?)Player(x)).ToArray())));
                var lady = a.LadyShowed(me);
                if (lady.Count > 0)
                    k.Add(B("rs-know", null, Label(L("The Lady of the Lake showed you", "Владычица Озера показала вам", "גבירת האגם הראתה לך")),
                        B("rs-col", null, lady.Select(x => (UiNode?)Line(x.id, false, null,
                            UiNode.T("rs-side " + (x.evil ? "rs-red" : "rs-teal"), Side(x.evil)))).ToArray())));
                return k;
            }

            protected override List<UiNode?> RoleFacts()
            {
                string c = a.Char(me!);
                bool evil = a.IsSpy(me!);
                string colour = evil ? "rs-red" : "rs-teal";
                var f = new List<UiNode?>
                {
                    B("rs-idcard " + colour, null, Ic(evil ? "spy" : "res"), UiNode.T("rs-pl-n", a.Name(me!))),
                    Label(Side(evil)),
                    UiNode.T("rs-big " + colour, CharName(c)),
                    UiNode.T("rs-p", CharText(c)),
                };
                f.AddRange(Known());
                return f;
            }

            protected override UiNode RoleCard()
                => B("rs-center rs-role", null, RoleFacts().ToArray())
                    .Add(Btn("rs-btn narrow", L("Ready", "Готов", "מוכן"), nameof(ResistanceGameFlow.Ready)));

            protected override List<UiNode?> Header()
            {
                var h = base.Header();
                if (a.Opt("lady"))
                    h.Add(UiNode.T("rs-hint", CharName("lady") + ": " + a.Name(a.Attr("lady"))));
                return h;
            }

            // ---- the waiting room: the host chooses the characters ----
            protected override UiNode? LobbyOptions()
            {
                var opts = B("rs-opts", null, UiNode.T("rs-opt on fixed", CharName("merlin")), UiNode.T("rs-opt on fixed evil", CharName("assassin")));
                foreach (var o in Options)
                {
                    bool on = a.Opt(o);
                    string cls = "rs-opt" + (on ? " on" : "") + (EvilOptions.Contains(o) ? " evil" : "");
                    if (host) opts.Add(Btn(cls, CharName(o), "@option", new() { { "name", o }, { "value", on ? "0" : "1" } }));
                    else if (on) opts.Add(UiNode.T(cls + " fixed", CharName(o)));
                }
                return B("rs-optbox", null, Label(L("Characters in this game", "Персонажи этой игры", "הדמויות במשחק הזה")), opts);
            }

            protected override string? StartBlocker(int players)
                => a.EvilChosen <= SpyCount(players) ? null
                 : L($"Too many Evil characters for {players} players", $"Слишком много персонажей Зла для {players} игроков", $"יותר מדי דמויות רשע ל-{players} שחקנים");

            // ---- the two phases of its own ----
            protected override List<UiNode?>? PhaseScreen(string phase) => phase switch
            {
                "assassin" => Assassin(),
                "lady" => Lady(),
                "ladySeen" => LadySeen(),
                _ => null,
            };

            private List<UiNode?> Assassin()
            {
                bool mine = me != null && a.Char(me) == "assassin";
                string aim = a.Attr("aim");
                var ring = Ring(id => Player(id, id == aim ? "aim" : "", false, id == aim ? Mark(false) : null,
                                             mine && id != me ? nameof(AvalonGameFlow.Aim) : null),
                    B("rs-core", null, UiNode.T("rs-h2 rs-red", L("Who is Merlin?", "Кто Мерлин?", "מי מרלין?")), Ic("x", "rs-red rs-coreic")));
                return new List<UiNode?>
                {
                    Top(), Track(),
                    Label(L("Three quests succeeded · Evil's last chance", "Три квеста удались · последний шанс Зла", "שלושה מסעות הצליחו · ההזדמנות האחרונה של הרשע")),
                    ring,
                    mine ? Btn("rs-btn danger", L("Assassinate", "Убить", "התנקש"), aim == "" ? null : nameof(AvalonGameFlow.Assassinate), null, aim == "")
                         : B("rs-status", L("The Assassin is choosing whom to strike.", "Убийца выбирает жертву.", "המתנקש בוחר במי לפגוע.")),
                };
            }

            private List<UiNode?> Lady()
            {
                string holder = a.Attr("lady");
                bool mine = me == holder;
                var ring = Ring(id => Player(id, id == holder ? "leader" : a.LadyCanLook(id) ? "" : "off", false, null,
                                             mine && a.LadyCanLook(id) ? nameof(AvalonGameFlow.LadyLook) : null),
                    B("rs-core", null, UiNode.T("rs-h2", CharName("lady")), UiNode.T("rs-num", a.Name(holder))));
                var s = Header();
                s.Add(ring);
                s.Add(B("rs-status", mine
                    ? L("Choose a player: you alone will see their true loyalty.", "Выберите игрока: только вы увидите его истинную сторону.", "בחר שחקן: רק אתה תראה את הנאמנות האמיתית שלו.")
                    : L($"{a.Name(holder)} is choosing whose loyalty to examine.", $"{a.Name(holder)} выбирает, чью сторону проверить.", $"{a.Name(holder)} בוחר את מי לבדוק.")));
                return s;
            }

            private List<UiNode?> LadySeen()
            {
                string holder = a.Attr("lady"), target = a.Attr("ladyTarget");
                if (me != holder)
                    return new List<UiNode?>
                    {
                        Top(),
                        B("rs-center", null, Label(CharName("lady")),
                            B("rs-row", null, Player(holder, "leader"), Player(target, "on")),
                            UiNode.T("rs-p", L($"{a.Name(holder)} is looking at {a.Name(target)}'s loyalty. The token passes to {a.Name(target)}.",
                                               $"{a.Name(holder)} узнаёт сторону игрока {a.Name(target)}. Жетон переходит к {a.Name(target)}.",
                                               $"{a.Name(holder)} בודק את הנאמנות של {a.Name(target)}. האסימון עובר אל {a.Name(target)}."))),
                    };
                bool evil = a.IsSpy(target);
                string colour = evil ? "rs-red" : "rs-teal";
                return new List<UiNode?>
                {
                    Top(),
                    B("rs-center rs-pop-in", null, Label(CharName("lady")),
                        Player(target),
                        Ic(evil ? "spy" : "res", "rs-seal " + colour),
                        UiNode.T("rs-big " + colour, Side(evil)),
                        UiNode.T("rs-p", L("Only you see this. You may tell the table whatever you like.", "Это видите только вы. Остальным можете сказать что угодно.", "רק אתה רואה את זה. לשולחן אתה יכול לומר מה שתרצה.")),
                        Btn("rs-btn narrow", L("Continue", "Продолжить", "המשך"), nameof(AvalonGameFlow.LadyDone))),
                };
            }

            // ---- the end: who won, and who was who ----
            protected override List<UiNode?> Over()
            {
                bool evilWon = a.Attr("winnerRole") == "spy";
                string colour = evilWon ? "rs-red" : "rs-teal", aim = a.Attr("aim");
                string reason = a.Attr("winReason") switch
                {
                    "merlin" => L($"The Assassin found Merlin: {a.Name(aim)}", $"Убийца нашёл Мерлина: {a.Name(aim)}", $"המתנקש מצא את מרלין: {a.Name(aim)}"),
                    "rejects" => L("5 teams rejected", "Отклонено команд: 5", "5 צוותים נדחו"),
                    _ when evilWon => L("3 quests failed", "Провалено квестов: 3", "3 מסעות נכשלו"),
                    _ => aim == "" ? L("3 quests succeeded", "Выполнено квестов: 3", "3 מסעות הצליחו")
                                   : L($"The Assassin struck {a.Name(aim)} — not Merlin", $"Убийца выбрал игрока {a.Name(aim)} — это не Мерлин", $"המתנקש פגע ב-{a.Name(aim)} — לא מרלין"),
                };

                var dossier = B("rs-dossier", null, Rule(L("Who was who", "Кто кем был", "מי היה מי")));
                foreach (var id in occ)
                {
                    bool evil = a.IsSpy(id);
                    dossier.Add(B("rs-file", null,
                        Ic(evil ? "spy" : "res", evil ? "rs-red" : "rs-teal"),
                        UiNode.T("rs-seat-n", a.Name(id)),
                        id == me ? UiNode.T("rs-tag dim", L("You", "Вы", "אתה")) : null,
                        UiNode.T("rs-side " + (evil ? "rs-red" : "rs-teal"), CharName(a.Char(id)))));
                }
                var results = a.Results;
                var minis = B("rs-minis");
                for (int m = 1; m <= 5; m++)
                    minis.Add(m > results.Count ? B("rs-mini none", m.ToString())
                        : B("rs-mini " + (results[m - 1] == "S" ? "yes" : "no"), null, Ic(results[m - 1] == "S" ? "check" : "x")).Toggles("m" + m));
                dossier.Add(Rule(Tx("missions")), minis);
                if (results.Count > 0) dossier.Add(UiNode.T("rs-hint", Tx("tapHint2")));

                return new List<UiNode?>
                {
                    Top(false),
                    B("rs-center", null,
                        Ic(evilWon ? "spy" : "res", "rs-seal " + colour),
                        Label(reason),
                        UiNode.T("rs-big " + colour, evilWon ? L("Evil wins", "Зло побеждает", "הרשע מנצח") : L("Good wins", "Добро побеждает", "הטוב מנצח")),
                        dossier,
                        B("rs-stack", null,
                            host ? Btn("rs-btn primary narrow", L("New game", "Новая игра", "משחק חדש"), "@restart") : null,
                            Btn("rs-btn narrow", L("Back to games", "К списку игр", "חזרה למשחקים"), "@back"))),
                };
            }

            protected override UiNode Rules()
            {
                UiNode Entry(string c, bool evil) => B("rs-step", null, Ic(evil ? "spy" : "res", evil ? "rs-red" : "rs-teal"),
                    B("", null, UiNode.T("rs-step-h", CharName(c)), UiNode.T("rs-t", CharText(c))));
                var sheet = B("rs-sheet", null,
                    Close("info"),
                    Label(L("How to play", "Как играть", "איך משחקים")),
                    UiNode.T("rs-h1", "Avalon"),
                    UiNode.T("rs-t rs-mute", L(
                        "Good and Evil at King Arthur's court, for 5 to 10 players. Each round the leader proposes a team for a quest and everyone votes on it; the team then plays Success or Fail cards in secret. Good needs three successful quests. Evil needs three failed ones, or five rejected teams in a row.",
                        "Добро и Зло при дворе короля Артура, для 5–10 игроков. Каждый раунд лидер предлагает команду для квеста, и все голосуют; затем команда тайно играет карты «Успех» или «Провал». Добру нужны три успешных квеста. Злу — три проваленных или пять отклонённых команд подряд.",
                        "טוב ורשע בחצר המלך ארתור, ל-5 עד 10 שחקנים. בכל סבב המנהיג מציע צוות למסע וכולם מצביעים עליו; אחר כך הצוות משחק בסתר קלפי הצלחה או כישלון. הטוב צריך שלושה מסעות מוצלחים. הרשע צריך שלושה כושלים, או חמישה צוותים שנדחו ברצף.")),
                    UiNode.T("rs-t rs-mute", L(
                        "But three successful quests are not the end: the Assassin then names one player as Merlin. If that is right, Evil wins after all.",
                        "Но три успешных квеста — ещё не конец: Убийца называет игрока, которого считает Мерлином. Если он прав, побеждает Зло.",
                        "אבל שלושה מסעות מוצלחים אינם הסוף: המתנקש נוקב בשמו של שחקן אחד כמרלין. אם צדק, הרשע מנצח בכל זאת.")),
                    Rule(L("Characters in this game", "Персонажи этой игры", "הדמויות במשחק הזה")),
                    Entry("merlin", false), Entry("assassin", true));
                foreach (var o in Options.Where(a.Opt)) sheet.Add(Entry(o, EvilOptions.Contains(o)));
                sheet.Add(Entry("servant", false), Entry("minion", true),
                    Btn("rs-btn", L("Games list", "Список игр", "רשימת המשחקים"), "@back"));
                return B("rs-pop", null, sheet).SetId("info");
            }
        }
    }
}
