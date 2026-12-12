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
    // the state: role:<seat> is the side the seat is on NOW, "resistance" (Good) or "spy" (Evil).
    // On top of it:
    //   char:<seat>   the character. Good: merlin, percival, cleric, troublemaker, untrustworthy,
    //                 lancelotG, servant (no power). Evil: assassin, morgana, mordred, oberon, lunatic,
    //                 brute, revealer, trickster, lancelotE, minion (no power).
    //   opt:<name>    what the host switched on in the waiting room: a character ("1"), the two
    //                 Lancelots (opt:lancelot = "1" they know each other, "v1" / "v2" the two
    //                 variants where they change sides), the Lady of the Lake (opt:lady).
    //                 Merlin and the Assassin are always in.
    //   cleric:<seat> what the Cleric was shown about the first leader ("<seat>=1" Evil / "=0" Good).
    //   know:<seat>   what the Lady of the Lake showed that seat (same form, comma separated).
    //   revealed      the Revealer's seat, once two quests have failed. Public.
    //   alleg         the Lancelots' allegiance cards, one per quest, "N" no change / "S" switch.
    //                 Variant 1: drawn as each quest begins. Variant 2: all five known from the start.
    //   Quest cards   besides "success" and "fail": "magic" (the Sorcerers; an odd number of them turns
    //                 the outcome around), "rogueSuccess" / "rogueFail" (the Rogues), "goodMsg" /
    //                 "evilMsg" (the Messengers). msgs:<seat> counts the messages a seat has sent.
    //   excal, watch  who on the proposed team carries Excalibur / is under the Watch token.
    //   saw:<seat>    quest cards that seat alone was shown ("quest:seat:card", comma separated):
    //                 by Excalibur, or as the leader with the Trapper.
    //   trapped       the team member whose card the leader set aside on this quest (it does not count).
    //   In the history, besides the proposals and the quests:
    //                 X|quest|holder|target   Excalibur ("" = left in its sheath);  T|quest|leader|seat   the Trapper.
    //   Phases of its own:
    //     "lady" / "ladyPass" / "ladySeen"  after quests 2, 3 and 4 the holder of the Lady of the
    //                 Lake picks a player, that player passes a loyalty card, the holder looks at it;
    //                 the token then passes to that player.
    //     "excalibur" the cards are played: the holder of Excalibur may make one other member switch.
    //     "trap"      the Trapper: the leader looks at one played card and sets it aside.
    //     "recruit"   three quests succeeded and the Untrustworthy Servant is in the game: the
    //                 Assassin names who that is. Right: the Servant turns Evil and strikes instead.
    //     "assassin"  the striker (attribute "striker") names Merlin - Evil's last chance.
    public class AvalonGameFlow : ResistanceGameFlow
    {
        public AvalonGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.AVALON;
        }

        public override string? Css => "avalon/ui.css";
        protected override string[] SeatSecretKeys => new[] { "role:", "mcard:", "char:", "know:", "cleric:", "msgs:", "saw:" };

        // ============================ the host's options ============================
        protected static readonly string[] GoodOptions = { "percival", "cleric", "troublemaker", "untrustworthy", "rogueG" };
        protected static readonly string[] EvilOptions = { "morgana", "mordred", "oberon", "lunatic", "brute", "revealer", "trickster", "rogueE" };
        protected static readonly string[] LancelotModes = { "1", "v1", "v2" };
        // Modules: rules that are switched on whole. "sorcerers" brings two characters, "messengers" three;
        // "msgAssassin" lets the Assassin name both Good Messengers instead of Merlin.
        protected static readonly string[] Modules = { "lady", "excalibur", "trapper", "sorcerers", "messengers", "msgAssassin" };
        protected bool Opt(string name) => Attr("opt:" + name) != "";
        /// <summary>"" no Lancelots; "1" they know each other; "v1" / "v2" they change sides.</summary>
        protected string Lancelot => Attr("opt:lancelot");
        protected bool LancelotSwitches => Lancelot is "v1" or "v2";
        /// <summary>The characters the options ask for on each side; Merlin and the Assassin are always there.</summary>
        protected int EvilChosen => 1 + EvilOptions.Count(Opt) + (Lancelot != "" ? 1 : 0) + (Opt("sorcerers") ? 1 : 0) + (Opt("messengers") ? 1 : 0);
        protected int GoodChosen => 1 + GoodOptions.Count(Opt) + (Lancelot != "" ? 1 : 0) + (Opt("sorcerers") ? 1 : 0) + (Opt("messengers") ? 2 : 0);

        public override bool SetOption(string? userId, string name, string value)
        {
            if (userId == null || userId != GameData.CreatorId) return false;
            if (GameData.GameStatus == GameStatusEnum.PLAY) return false;
            if (name == "lancelot")
            {
                if (LancelotModes.Contains(value)) GameData.Attributes["opt:lancelot"] = value; else GameData.Attributes.Remove("opt:lancelot");
                return true;
            }
            if (!Modules.Contains(name) && !GoodOptions.Contains(name) && !EvilOptions.Contains(name)) return false;
            bool on = value == "1";
            Set(name, on);
            if (name == "morgana" && on) Set("percival", true);      // Morgana is there to confuse Percival
            if (name == "percival" && !on) Set("morgana", false);
            if (name == "msgAssassin" && on) Set("messengers", true);    // that rule is about the Messengers
            if (name == "messengers" && !on) Set("msgAssassin", false);
            return true;
        }
        private void Set(string name, bool on)
        {
            if (on) GameData.Attributes["opt:" + name] = "1"; else GameData.Attributes.Remove("opt:" + name);
        }

        // ============================ characters and what they know ============================
        protected static readonly HashSet<string> EvilChars = new()
            { "assassin", "morgana", "mordred", "oberon", "lunatic", "brute", "revealer", "trickster", "lancelotE", "rogueE", "sorcererE", "evilM", "minion" };
        protected string Char(string id) => GameData.Attributes.GetValueOrDefault("char:" + id, IsSpy(id) ? "minion" : "servant");
        /// <summary>The side the character began on. The Lancelots and a recruited Servant may be on the other one now (IsSpy).</summary>
        protected bool BeganEvil(string id) => EvilChars.Contains(Char(id));
        protected string? SeatOf(string character) => Occupied().FirstOrDefault(x => Char(x) == character);

        protected override void AfterRolesDealt(List<string> seats, Random rnd)
        {
            var evil = seats.Where(IsSpy).OrderBy(_ => rnd.Next()).ToList();
            var good = seats.Where(s => !IsSpy(s)).OrderBy(_ => rnd.Next()).ToList();
            var evilChars = new List<string> { "assassin" }; evilChars.AddRange(EvilOptions.Where(Opt));
            var goodChars = new List<string> { "merlin" }; goodChars.AddRange(GoodOptions.Where(Opt));
            if (Lancelot != "") { evilChars.Add("lancelotE"); goodChars.Add("lancelotG"); }
            if (Opt("sorcerers")) { evilChars.Add("sorcererE"); goodChars.Add("sorcererG"); }
            if (Opt("messengers")) { evilChars.Add("evilM"); goodChars.Add("seniorM"); goodChars.Add("juniorM"); }
            for (int i = 0; i < evil.Count; i++) GameData.Attributes["char:" + evil[i]] = i < evilChars.Count ? evilChars[i] : "minion";
            for (int i = 0; i < good.Count; i++) GameData.Attributes["char:" + good[i]] = i < goodChars.Count ? goodChars[i] : "servant";

            if (Opt("lady"))
            {
                // The Lady of the Lake starts with the player on the Leader's right.
                var occ = Occupied();
                GameData.Attributes["lady"] = occ[(occ.IndexOf(Leader) - 1 + occ.Count) % occ.Count];
                GameData.Attributes["ladyUsed"] = "";
            }
            // The Cleric is shown the first leader's loyalty card (a Trickster shows Good, a Troublemaker Evil).
            if (SeatOf("cleric") is { } cleric)
                GameData.Attributes["cleric:" + cleric] = Leader + "=" + (Char(Leader) == "trickster" ? "0" : PassRule(Leader) == "evil" ? "1" : "0");
            // Variant 2: five allegiance cards out of seven (two of them Switch) lie above the quests from the start.
            if (Lancelot == "v2")
                GameData.Attributes["alleg"] = string.Join(",", "NNNNNSS".OrderBy(_ => rnd.Next()).Take(5));
            BeginQuest();
        }

        /// <summary>
        /// A new quest begins. With the Lancelot variants its allegiance card comes up (variant 1
        /// draws it now: six cards, two of them Switch), and on a Switch the two Lancelots change
        /// sides - for their quest cards and for who wins.
        /// </summary>
        protected void BeginQuest()
        {
            if (!LancelotSwitches) return;
            string quest = MissionNum.ToString();
            if (Attr("allegAt") == quest) return;
            GameData.Attributes["allegAt"] = quest;
            var cards = Attr("alleg").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (Lancelot == "v1")
            {
                int left = 6 - cards.Count, switches = 2 - cards.Count(c => c == "S");
                cards.Add(Random.Shared.Next(left) < switches ? "S" : "N");
                GameData.Attributes["alleg"] = string.Join(",", cards);
            }
            if (cards[MissionNum - 1] != "S") return;
            string? g = SeatOf("lancelotG"), e = SeatOf("lancelotE");
            if (g == null || e == null) return;
            (GameData.Attributes["role:" + g], GameData.Attributes["role:" + e]) = (GameData.Attributes["role:" + e], GameData.Attributes["role:" + g]);
        }

        /// <summary>
        /// What one seat was shown about another when the game began: "evil", "merlin?" (Merlin or
        /// Morgana), "assassin", "lancelotE" / "lancelotG" (the Lancelot of that name), "junior" (the Junior
        /// Messenger), or "". The Evil Rogue and the Evil Sorcerer keep their eyes shut and their hands down:
        /// nobody is shown them, and they are shown nobody.
        /// </summary>
        protected string Sees(string viewer, string other)
        {
            if (viewer == other) return "";
            string mine = Char(viewer), theirs = Char(other);
            if (mine == "merlin") return (BeganEvil(other) && theirs is not ("mordred" or "rogueE" or "sorcererE")) || theirs == "untrustworthy" ? "evil" : "";
            if (mine == "percival") return theirs is "merlin" or "morgana" ? "merlin?" : "";
            if (mine == "untrustworthy") return theirs == "assassin" ? "assassin" : "";
            if (mine == "lancelotG") return !LancelotSwitches && theirs == "lancelotE" ? "lancelotE" : "";
            if (mine == "seniorM") return theirs == "juniorM" ? "junior" : "";
            if (!BeganEvil(viewer) || mine is "oberon" or "rogueE" or "sorcererE") return "";
            // In the variants the Evil Lancelot keeps his eyes shut: the others know him, he knows nobody.
            if (mine == "lancelotE" && LancelotSwitches) return "";
            if (mine == "lancelotE" && theirs == "lancelotG") return "lancelotG";
            if (theirs == "lancelotE" && LancelotSwitches) return "lancelotE";
            return BeganEvil(other) && theirs is not ("oberon" or "rogueE" or "sorcererE") ? "evil" : "";
        }

        private static List<(string id, bool evil)> Shown(string list)
            => list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=')).Select(x => (x[0], x[1] == "1")).ToList();
        /// <summary>What the Lady of the Lake has shown this seat: (player, the card they passed was Evil).</summary>
        protected List<(string id, bool evil)> LadyShowed(string viewer) => Shown(Attr("know:" + viewer));
        protected List<(string id, bool evil)> ClericShown(string viewer) => Shown(Attr("cleric:" + viewer));

        // ============================ quest cards ============================
        protected static bool IsFailCard(string card) => card is "fail" or "rogueFail" or "evilMsg";
        protected int MessagesBy(string id) => int.TryParse(Attr("msgs:" + id), out var v) ? v : 0;
        /// <summary>The cards turned over on each finished quest, in order.</summary>
        protected List<List<string>> QuestCards()
            => Attr("hist").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('|')).Where(f => f[0] == "M")
                .Select(f => f[4].Split(',', StringSplitOptions.RemoveEmptyEntries).ToList()).ToList();

        protected override List<string> Cards(string id)
        {
            string c = Char(id);
            var cards = base.Cards(id);
            if (c == "lunatic") cards = new() { "fail" };
            if (c == "brute" && MissionNum > 3) cards = new() { "success" };
            if (Lancelot == "v2" && c is "lancelotG" or "lancelotE") cards = new() { IsSpy(id) ? "fail" : "success" };
            if (c is "sorcererG" or "sorcererE") cards = new() { "success", "magic" };        // the Evil one cannot simply fail
            if (c == "rogueG" && Watched != id) cards.Add("rogueSuccess");
            if (c == "rogueE" && Watched != id) cards.Add("rogueFail");
            if (c is "seniorM" or "juniorM" && MessagesBy(id) < 2) cards.Add("goodMsg");       // twice a game each
            if (c == "evilM" && MessagesBy(id) < 2) cards.Add("evilMsg");
            return cards;
        }

        // ---- who carries what on the proposed team ----
        /// <summary>With a Rogue in the game the leader puts one team member under watch (five or six players: from the third quest).</summary>
        protected bool WatchInPlay => (Opt("rogueG") || Opt("rogueE")) && !(Occupied().Count <= 6 && MissionNum <= 2);
        /// <summary>The team member under the Watch token: a watched Rogue cannot play a Rogue card.</summary>
        protected string Watched => WatchInPlay && Team.Contains(Attr("watch")) ? Attr("watch") : "";
        /// <summary>The team member who carries Excalibur: never the leader.</summary>
        protected string Excal => Opt("excalibur") && Team.Contains(Attr("excal")) && Attr("excal") != Leader ? Attr("excal") : "";
        protected override int TeamNeed(int mission) => base.TeamNeed(mission) + (Opt("trapper") ? 1 : 0);
        protected override bool TeamReady() => (!Opt("excalibur") || Excal != "") && (!WatchInPlay || Watched != "");

        private void Give(string token, string leaderId, string seat)
        {
            if (Phase == "team" && leaderId == Leader && Team.Contains(seat)) GameData.Attributes[token] = seat;
        }
        protected override void AiEquipTeam(string leaderId, Random rnd)
        {
            var team = Team;
            var others = team.Where(x => x != leaderId).ToList();
            if (Opt("excalibur") && others.Count > 0) GameData.Attributes["excal"] = others[rnd.Next(others.Count)];
            if (WatchInPlay) GameData.Attributes["watch"] = team[rnd.Next(team.Count)];
        }

        // ---- the cards are played: Excalibur, then the Trapper, then what the cards add up to ----
        protected override void CardsAreIn()
        {
            foreach (var x in Team.Where(x => Attr("mcard:" + x) is "goodMsg" or "evilMsg"))
                GameData.Attributes["msgs:" + x] = (MessagesBy(x) + 1).ToString();
            GameData.Attributes.Remove("trapped");
            if (Excal != "") GameData.Attributes["phase"] = "excalibur"; else AfterExcalibur();
        }
        private void AfterExcalibur()
        {
            if (Opt("trapper")) GameData.Attributes["phase"] = "trap"; else Resolve();
        }
        // That seat alone has seen the card this team member played.
        private void Saw(string id, string seat)
        {
            var list = Attr("saw:" + id);
            GameData.Attributes["saw:" + id] = (list == "" ? "" : list + ",") + $"{MissionNum}:{seat}:{Attr("mcard:" + seat)}";
        }
        /// <summary>Excalibur: one other member's card becomes its opposite (target "": left alone), and the holder sees the card that was played.</summary>
        private void DoExcalibur(string id, string target)
        {
            if (Phase != "excalibur" || id != Excal) return;
            if (target != "" && (!Team.Contains(target) || target == id)) return;
            if (target != "")
            {
                Saw(id, target);
                string card = Attr("mcard:" + target);
                GameData.Attributes["mcard:" + target] = IsFailCard(card) || card == "magic" ? "success" : "fail";
            }
            AppendHist($"X|{MissionNum}|{id}|{target}");
            AfterExcalibur();
        }
        /// <summary>The Trapper: the leader looks at one played card and sets it aside; it does not count.</summary>
        private void DoTrap(string id, string target)
        {
            if (Phase != "trap" || id != Leader || !Team.Contains(target)) return;
            Saw(id, target);
            GameData.Attributes["trapped"] = target;
            AppendHist($"T|{MissionNum}|{id}|{target}");
            Resolve();
        }
        protected override List<string> PlayedCards() => Team.Where(x => x != Attr("trapped")).Select(x => Attr("mcard:" + x)).ToList();

        protected override (bool success, int fails) Outcome(List<string> cards)
        {
            int fails = cards.Count(IsFailCard);
            if (MissionNum == 5 && Opt("messengers"))
            {
                // The fifth quest: the messages of the whole game call for backup. Three Good ones take a
                // fail card away, two Evil ones add one; both together cancel out.
                var all = QuestCards().SelectMany(q => q).Concat(cards).ToList();
                bool good = all.Count(c => c == "goodMsg") >= 3, evil = all.Count(c => c == "evilMsg") >= 2;
                if (good && !evil && fails > 0) fails--;
                if (evil && !good) fails++;
            }
            bool success = fails < FailsNeeded(Occupied().Count, MissionNum);
            if (cards.Count(c => c == "magic") % 2 == 1) success = !success;     // magic turns the outcome around; twice is back again
            return (success, fails);
        }

        protected override string AiCard(string id, Random rnd)
        {
            var may = Cards(id);
            if (may.Contains("rogueSuccess")) return "rogueSuccess";
            if (may.Contains("rogueFail")) return "rogueFail";
            if (may.Contains("goodMsg") && MissionNum >= 3) return "goodMsg";
            if (may.Contains("evilMsg")) return "evilMsg";
            if (Char(id) == "sorcererE") return rnd.Next(2) == 0 ? "magic" : "success";
            return base.AiCard(id, rnd);
        }

        // ============================ the end: Evil's last chance ============================
        protected override void EndWith(string winnerRole, string reason)
        {
            // Three successful quests do not end it: Evil may still find Merlin - and before that,
            // the Assassin may try to recruit the Untrustworthy Servant.
            if (winnerRole == "resistance" && reason == "missions")
            {
                GameData.Attributes["striker"] = SeatOf("assassin") ?? "";
                GameData.Attributes["phase"] = SeatOf("untrustworthy") != null ? "recruit" : "assassin";
                return;
            }
            base.EndWith(winnerRole, reason);
        }

        private bool MayAim(string id) => (Phase == "recruit" && Char(id) == "assassin") || (Phase == "assassin" && id == Attr("striker"));

        private void DoRecruit(string id, string target)
        {
            if (Phase != "recruit" || !MayAim(id) || !IsOccupied(target) || target == id) return;
            bool found = Char(target) == "untrustworthy";
            GameData.Attributes["recruit"] = target + "=" + (found ? "1" : "0");
            if (found)
            {
                GameData.Attributes["role:" + target] = "spy";
                GameData.Attributes["striker"] = target;
            }
            GameData.Attributes.Remove("aim");
            GameData.Attributes["phase"] = "assassin";
        }

        // The striker names Merlin - or, where the host allowed it and he says so first, both Good Messengers.
        private void DoAssassinate(string id)
        {
            if (Phase != "assassin" || !MayAim(id)) return;
            bool pair = Attr("aimMode") == "messengers";
            var aims = Attr("aim").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(x => IsOccupied(x) && x != id).ToList();
            if (aims.Count != (pair ? 2 : 1)) return;
            bool hit = pair ? aims.All(x => Char(x) is "seniorM" or "juniorM") : Char(aims[0]) == "merlin";
            if (hit) base.EndWith("spy", pair ? "messengers" : "merlin");
            else base.EndWith("resistance", "missions");
        }

        public override string ResultText(string lang)
        {
            if (!GameData.Attributes.ContainsKey("over")) return "";
            if (Attr("winReason") == "rogue")
                return T(lang, "A Rogue wins alone", "Разбойник победил в одиночку", "נוכל ניצח לבדו");
            if (Attr("winnerRole") != "spy")
                return T(lang, "Good wins — Merlin stayed hidden", "Добро победило — Мерлин не раскрыт", "הטוב ניצח — מרלין נשאר חסוי");
            return Attr("winReason") switch
            {
                "merlin" => T(lang, "Evil wins — Merlin was assassinated", "Зло победило — Мерлин убит", "הרשע ניצח — מרלין חוסל"),
                "messengers" => T(lang, "Evil wins — the Messengers were found", "Зло победило — Гонцы раскрыты", "הרשע ניצח — השליחים נחשפו"),
                "rejects" => T(lang, "Evil wins — 5 rejected teams", "Зло победило — 5 отклонённых команд", "הרשע ניצח — 5 צוותים נדחו"),
                _ => T(lang, "Evil wins — 3 failed quests", "Зло победило — 3 проваленных квеста", "הרשע ניצח — 3 מסעות נכשלו"),
            };
        }

        // ============================ after a quest: the Revealer, the Lady of the Lake ============================
        protected override void AfterMissionResult()
        {
            int quest = MissionNum;                       // the one that has just been resolved
            if (Attr("revealed") == "" && Results.Count(r => r == "F") == 2 && SeatOf("revealer") is { } revealer)
                GameData.Attributes["revealed"] = revealer;
            // A Rogue who played his Rogue card on his side's third quest and on an earlier one wins alone, there and then.
            var quests = QuestCards();
            foreach (var (rogue, card, mark) in new[] { ("rogueG", "rogueSuccess", "S"), ("rogueE", "rogueFail", "F") })
                if (Results.Last() == mark && Results.Count(r => r == mark) == 3 && SeatOf(rogue) is { } seat
                    && quests.Last().Contains(card) && quests.Count(q => q.Contains(card)) >= 2)
                {
                    base.EndWith(mark == "S" ? "resistance" : "spy", "rogue");
                    GameData.Attributes["winnerIds"] = seat;
                    return;
                }
            base.AfterMissionResult();
            if (Phase != "team") return;
            if (Opt("lady") && quest >= 2 && quest <= 4) GameData.Attributes["phase"] = "lady";
            else BeginQuest();
        }

        /// <summary>The Lady cannot be used on her holder, nor on anyone who has already used her.</summary>
        protected bool LadyCanLook(string target)
            => IsOccupied(target) && target != Attr("lady") && !Attr("ladyUsed").Split(',').Contains(target);

        /// <summary>The loyalty card a checked player may pass: "good", "evil" or "any" (the Trickster chooses; the Troublemaker must lie).</summary>
        protected string PassRule(string id) => Char(id) switch
        {
            "trickster" => "any",
            "troublemaker" => IsSpy(id) ? "good" : "evil",
            _ => IsSpy(id) ? "evil" : "good",
        };

        private void DoLadyLook(string id, string target)
        {
            if (Phase != "lady" || id != Attr("lady") || !LadyCanLook(target)) return;
            GameData.Attributes["ladyTarget"] = target;
            GameData.Attributes["phase"] = "ladyPass";
        }

        private void DoLadyPass(string id, string card)
        {
            if (Phase != "ladyPass" || id != Attr("ladyTarget")) return;
            string rule = PassRule(id), holder = Attr("lady");
            bool evil = rule == "any" ? card == "evil" : rule == "evil";
            var seen = Attr("know:" + holder);
            GameData.Attributes["know:" + holder] = (seen == "" ? "" : seen + ",") + id + "=" + (evil ? "1" : "0");
            GameData.Attributes["phase"] = "ladySeen";
        }

        private void DoLadyDone(string id)
        {
            if (Phase != "ladySeen" || id != Attr("lady")) return;
            GameData.Attributes["ladyUsed"] = string.Join(",", Attr("ladyUsed").Split(',', StringSplitOptions.RemoveEmptyEntries).Append(id));
            GameData.Attributes["lady"] = Attr("ladyTarget");
            GameData.Attributes.Remove("ladyTarget");
            GameData.Attributes["phase"] = "team";
            BeginQuest();
        }

        // ============================ player actions ============================
        [GameAction] public async Task Aim(ExecuteActionData d)
        {
            string id = d.Player!.Id, target = Arg(d, "seat");
            if (MayAim(id) && IsOccupied(target) && target != id)
            {
                // Naming both Good Messengers takes two players; anything else, one.
                bool pair = Phase == "assassin" && Attr("aimMode") == "messengers";
                var aims = pair ? Attr("aim").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList() : new List<string>();
                if (!aims.Remove(target) && aims.Count < 2) aims.Add(target);
                GameData.Attributes["aim"] = pair ? string.Join(",", aims) : target;
            }
            await Task.CompletedTask;
        }
        [GameAction] public async Task AimMode(ExecuteActionData d)
        {
            if (Phase == "assassin" && MayAim(d.Player!.Id) && Opt("msgAssassin"))
            {
                GameData.Attributes["aimMode"] = Arg(d, "mode") == "messengers" ? "messengers" : "merlin";
                GameData.Attributes.Remove("aim");
            }
            await Task.CompletedTask;
        }
        [GameAction] public async Task GiveExcalibur(ExecuteActionData d) { Give("excal", d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }
        [GameAction] public async Task GiveWatch(ExecuteActionData d)     { Give("watch", d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }
        [GameAction] public async Task Excalibur(ExecuteActionData d)     { DoExcalibur(d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }
        [GameAction] public async Task Trap(ExecuteActionData d)          { DoTrap(d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }
        [GameAction] public async Task Recruit(ExecuteActionData d)     { DoRecruit(d.Player!.Id, Attr("aim")); await Task.CompletedTask; }
        [GameAction] public async Task Assassinate(ExecuteActionData d) { DoAssassinate(d.Player!.Id); await Task.CompletedTask; }
        [GameAction] public async Task LadyLook(ExecuteActionData d)    { DoLadyLook(d.Player!.Id, Arg(d, "seat")); await Task.CompletedTask; }
        [GameAction] public async Task LadyPass(ExecuteActionData d)    { DoLadyPass(d.Player!.Id, Arg(d, "card")); await Task.CompletedTask; }
        [GameAction] public async Task LadyDone(ExecuteActionData d)    { DoLadyDone(d.Player!.Id); await Task.CompletedTask; }

        // ============================ AI ============================
        private bool OwnPhase(string phase) => phase is "recruit" or "assassin" or "lady" or "ladyPass" or "ladySeen" or "excalibur" or "trap";

        public override bool IsAITurn(PlayerData player) => Phase switch
        {
            "recruit" or "assassin" => MayAim(player.Id),
            "lady" or "ladySeen" => player.Id == Attr("lady"),
            "ladyPass" => player.Id == Attr("ladyTarget"),
            "excalibur" => player.Id == Excal,
            "trap" => player.Id == Leader,
            _ => base.IsAITurn(player),
        };

        // The players a bot may name in a phase where it picks one.
        private List<string> Pool(string id) => Phase switch
        {
            "lady" => Occupied().Where(LadyCanLook).ToList(),
            "excalibur" => Team.Where(x => x != id).ToList(),
            "trap" => Team,
            _ => Occupied().Where(x => x != id).ToList(),
        };

        protected override Func<Task<object?>>? PrepareAI(PlayerData player)
        {
            string phase = Phase;
            if (!OwnPhase(phase)) return base.PrepareAI(player);
            // Passing a loyalty card and looking at one take no thought.
            if (!IsAITurn(player) || phase is "ladyPass" or "ladySeen") return null;

            var id = player.Id;
            string moment = Moment();
            string? brief = null; object? schema = null;
            if (Llm.On)
            {
                var letters = Pool(id).Select(Letter).ToList();
                if (phase == "excalibur") letters.Add("none");
                brief = Brief(id) + "\n\n" + (phase switch
                {
                    "assassin" => "Three quests have succeeded. It is on you to strike: name the one player you believe is Merlin. Merlin knew who was Evil from the start - "
                                + "look for the Good player whose votes and teams were too well informed. ",
                    "recruit" => "Three quests have succeeded. Before the assassination you get one guess: name the player you believe is the Untrustworthy Servant - "
                               + "a Good player who knows who you are and whom Merlin takes for Evil. If you are right, that player joins Evil and names Merlin in your place. ",
                    "excalibur" => "The team has played its cards face down. You hold Excalibur: you may make ONE other team member switch the card they played "
                                 + "(a success becomes a fail and the other way round), and you alone then see the card they had played. Name that player, or \"none\" to leave the cards as they are. ",
                    "trap" => "The team has played its cards face down. As the leader you now set one played card aside: you alone will see it, and it will not count. "
                            + "Name the team member whose card you take. ",
                    _ => "You hold the Lady of the Lake. Choose one player whose loyalty card you will see in secret; the token then passes to that player. ",
                }) + "Answer as JSON: {\"why\": one short sentence, \"target\": the letter of the player}.";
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
            if (!OwnPhase(phase)) return await base.PlayAI(player, rnd, thought);
            if (!IsAITurn(player)) return false;

            var id = player.Id;
            if (phase == "ladySeen") { DoLadyDone(id); return true; }
            if (phase == "ladyPass") { DoLadyPass(id, "good"); return true; }   // a Trickster bot shows Good; everyone else has one card

            var occ = Occupied();
            string? letter = thought is Thought t && t.moment == Moment() ? Word(t.answer, "target") : null;
            int at = letter is { Length: 1 } ? letter[0] - 'A' : -1;
            string? named = at >= 0 && at < occ.Count ? occ[at] : null;
            var pool = Pool(id);
            if (named == null || !pool.Contains(named))
            {
                // No usable name. By its own rules a bot leaves Excalibur alone unless it is Evil and a coin says
                // otherwise, and never strikes at a player it knows to be on its side.
                if (phase == "excalibur" && (letter == "none" || !IsSpy(id) || rnd.Next(2) == 0)) { DoExcalibur(id, ""); return true; }
                var blind = phase is "assassin" or "recruit" ? pool.Where(x => Sees(id, x) is "" or "merlin?").ToList() : pool;
                named = blind[rnd.Next(blind.Count)];
            }
            switch (phase)
            {
                case "assassin": GameData.Attributes.Remove("aimMode"); GameData.Attributes["aim"] = named; DoAssassinate(id); break;
                case "recruit": DoRecruit(id, named); break;
                case "excalibur": DoExcalibur(id, named); break;
                case "trap": DoTrap(id, named); break;
                default: DoLadyLook(id, named); break;
            }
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
          + "Mordred (Evil) is hidden from Merlin. Oberon (Evil) does not know the other Evil players, and they do not know him. "
          + "The Lunatic (Evil) must fail every quest he is on. The Brute (Evil) may fail only quests 1-3. The Revealer (Evil) is exposed to all after the second failed quest. "
          + "The Trickster (Evil) may show Good when his loyalty is checked; the Troublemaker (Good) must show Evil. The Cleric (Good) knows the first leader's side. "
          + "The Untrustworthy Servant (Good) knows the Assassin, and Merlin takes him for Evil; if three quests succeed the Assassin may guess who he is, and a right guess turns him Evil. "
          + "The two Lancelots, one Good and one Evil, may change sides during the game when a Switch allegiance card comes up. "
          + "The Sorcerers (one Good, one Evil) may play a \"magic\" card: an odd number of them on a quest turns its outcome around. "
          + "The Rogues may play a Rogue card that counts as an ordinary one; a Rogue who plays it on his side's third quest and on an earlier one wins alone. "
          + "The Messengers may play a message card that counts as an ordinary one; on the fifth quest three Good messages take one fail away and two Evil messages add one. "
          + "With Excalibur, one team member may make another switch the card he played; with the Trapper, teams are one bigger and the leader sets one played card aside. "
          + "Only the characters and modules listed for this game are in it.\n"
          + "Play like a strong human player. If you are Good: work out who is Evil from the public record and keep them off quests; a team that needs a fifth vote in a row must not be rejected. "
          + "If you are Merlin: steer Good with what you know, but never so openly that the Assassin can tell it is you. "
          + "If you are Evil: propose and vote as a Good player plausibly would, get Evil onto quests, fail quests unless there is a clear reason not to "
          + "(two fail cards on one quest give both away; when Good already has two quests you must fail), and watch for who behaves like Merlin.\n"
          + "Answer with JSON only.";

        private static string EnglishName(string c) => c switch
        {
            "merlin" => "Merlin", "assassin" => "the Assassin", "percival" => "Percival", "morgana" => "Morgana",
            "mordred" => "Mordred", "oberon" => "Oberon", "lunatic" => "the Lunatic", "brute" => "the Brute", "revealer" => "the Revealer",
            "trickster" => "the Trickster", "cleric" => "the Cleric", "troublemaker" => "the Troublemaker",
            "untrustworthy" => "the Untrustworthy Servant", "lancelotG" => "the Good Lancelot", "lancelotE" => "the Evil Lancelot",
            "lancelot" => "the two Lancelots",
            "sorcererG" => "the Good Sorcerer", "sorcererE" => "the Evil Sorcerer", "sorcerers" => "the two Sorcerers",
            "rogueG" => "the Good Rogue", "rogueE" => "the Evil Rogue",
            "seniorM" => "the Senior Messenger", "juniorM" => "the Junior Messenger", "evilM" => "the Evil Messenger", "messengers" => "the three Messengers",
            "minion" => "a Minion of Mordred (no special power)",
            _ => "a Loyal Servant of Arthur (no special power)",
        };

        protected override string RoleBrief(string id)
        {
            var occ = Occupied();
            string c = Char(id);
            string List(string what) => string.Join(", ", occ.Where(x => Sees(id, x) == what).Select(Letter));
            var s = $"You are {Letter(id)}. Your side: {(IsSpy(id) ? "EVIL" : "GOOD")}. Your character: {EnglishName(c)}. ";
            s += "Characters in this game: Merlin, the Assassin"
               + string.Concat(GoodOptions.Concat(EvilOptions).Where(Opt).Concat(new[] { "sorcerers", "messengers" }.Where(Opt)).Append(Lancelot != "" ? "lancelot" : "").Where(o => o != "").Select(o => ", " + EnglishName(o))) + ". ";
            if (c == "merlin")
                s += $"You know these players are Evil: {List("evil")}" + (Opt("mordred") ? " (Mordred is Evil too, and hidden from you)" : "")
                   + (Opt("untrustworthy") ? " (one of them is the Untrustworthy Servant, who is Good)" : "") + ".";
            else if (c == "percival")
                s += $"You were shown: {List("merlin?")}. " + (Opt("morgana") ? "One of them is Merlin and the other is Morgana (Evil); you do not know which is which." : "That is Merlin.");
            else if (c == "oberon")
                s += "You do not know who the other Evil players are, and they do not know you.";
            else if (c is "rogueE" or "sorcererE")
                s += "You do not know who the other Evil players are, and neither they nor Merlin know you.";
            else if (c == "untrustworthy")
                s += $"You know the Assassin is {List("assassin")}. Merlin takes you for Evil. You are Good" + (IsSpy(id) ? " no longer: the Assassin found you, and you now play for Evil." : ".");
            else if (c is "lancelotG" or "lancelotE")
                s += LancelotSwitches
                    ? "You and the other Lancelot, whom you do not know, change sides whenever a Switch allegiance card comes up; your side above is the one you are on now."
                      + (Lancelot == "v2" ? " While Evil you must play the fail card on every quest; while Good, success." : "")
                    : $"The other Lancelot is {List(c == "lancelotG" ? "lancelotE" : "lancelotG")}; you know each other."
                      + (c == "lancelotE" ? $" The other Evil players: {List("evil")}." : "");
            else if (BeganEvil(id))
                s += $"The Evil players you know: {List("evil")}" + (Opt("oberon") ? " (Oberon is Evil too, and unknown to you)" : "") + "."
                   + (List("lancelotE") != "" ? $" The Evil Lancelot is {List("lancelotE")} (he does not know you)." : "") + " Everyone else you take for Good."
                   + (c == "lunatic" ? " You must play the fail card on every quest you are on." : "")
                   + (c == "brute" ? " You may play the fail card only on quests 1-3." : "")
                   + (c == "revealer" ? " After the second failed quest everyone learns you are Evil." : "");
            else
                s += $"{SpyCount(occ.Count)} of the other players are Evil; you do not know which.";
            foreach (var (seat, evil) in ClericShown(id))
                s += $" You were shown at the start that the first leader, {Letter(seat)}, is {(evil ? "Evil" : "Good")}.";
            s += c switch
            {
                "sorcererG" or "sorcererE" => " As a Sorcerer you play success or \"magic\" on a quest; an odd number of magic cards on a quest turns its outcome around.",
                "rogueG" => " As the Good Rogue you may play \"rogueSuccess\" (it counts as success) unless you are under the Watch token. You win ALONE if you play it on the third successful quest and on at least one earlier quest.",
                "rogueE" => " As the Evil Rogue you may play \"rogueFail\" (it counts as a fail) unless you are under the Watch token. You win ALONE if you play it on the third failed quest and on at least one earlier quest.",
                "seniorM" => $" The Junior Messenger is {List("junior")}. You may play \"goodMsg\" (it counts as success) twice in the game.",
                "juniorM" => " You may play \"goodMsg\" (it counts as success) twice in the game.",
                "evilM" => " You may play \"evilMsg\" (it counts as a fail) twice in the game.",
                _ => "",
            };
            var saw = Attr("saw:" + id).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).ToList();
            if (saw.Count > 0)
                s += " You alone were shown: " + string.Join("; ", saw.Select(x => $"on quest {x[0]} {Letter(x[1])} had played {x[2]}")) + ".";
            var lady = LadyShowed(id);
            if (lady.Count > 0)
                s += " The Lady of the Lake showed you: " + string.Join("; ", lady.Select(x => Letter(x.id) + " passed the " + (x.evil ? "Evil" : "Good") + " card")) + ".";
            // what everybody at the table knows
            if (Opt("lady")) s += $" The Lady of the Lake token is with {Letter(Attr("lady"))}.";
            if (Attr("revealed") != "") s += $" {Letter(Attr("revealed"))} is the Revealer and is known to all as Evil.";
            if (LancelotSwitches) s += $" Allegiance cards so far, by quest (N no change, S the Lancelots switch): {Attr("alleg")}.";
            var modules = Modules.Where(m => m != "msgAssassin" && m != "lady" && Opt(m)).ToList();
            if (modules.Count > 0) s += " Modules in play: " + string.Join(", ", modules) + ".";
            if (Excal != "") s += $" On this team {Letter(Excal)} carries Excalibur.";
            if (Watched != "") s += $" On this team {Letter(Watched)} is under the Watch token.";
            var turned = QuestCards();
            if (turned.Count > 0 && (modules.Count > 0 || Opt("rogueG") || Opt("rogueE")))
                s += " Cards turned over, by quest: " + string.Join("; ", turned.Select((q, i) => $"{i + 1}: {string.Join(" ", q)}")) + ".";
            if (Attr("recruit") is { Length: > 0 } r)
                s += $" The Assassin named {Letter(r.Split('=')[0])} as the Untrustworthy Servant: " + (r.EndsWith("=1") ? "right, that player is now Evil and strikes." : "wrong.");
            return s;
        }

        // =====================================================================================
        // THE SCREEN: The Resistance's, in Avalon's words, with the characters and the phases
        // of its own. Classes: GameContent/games/avalon/ui.css (on top of the Resistance's).
        // =====================================================================================
        protected override Ui NewUi(string? userId, string lang) => new AvalonUi(this, userId, lang);

        protected class AvalonUi : Ui
        {
            private readonly AvalonGameFlow a;
            public AvalonUi(AvalonGameFlow flow, string? userId, string lang) : base(flow, userId, lang) { a = flow; }

            protected override string RootClass => "rs av";
            protected override string MissionName(int m) => L($"Quest {m}", $"Квест {m}", $"מסע {m}");
            private string CardWord(string card) => card switch
            {
                "fail" => Tx("sabotage"),
                "magic" => L("Magic", "Магия", "קסם"),
                "rogueSuccess" => L("Rogue Success", "Успех Разбойника", "הצלחת נוכל"),
                "rogueFail" => L("Rogue Fail", "Провал Разбойника", "כישלון נוכל"),
                "goodMsg" => L("Good Message", "Весть Добра", "מסר טוב"),
                "evilMsg" => L("Evil Message", "Весть Зла", "מסר רע"),
                _ => Tx("success"),
            };

            // What a finished quest's cards were, and what was done with them - plus what this viewer alone was shown.
            protected override string CardsLine(int m, MissionRecData rec)
            {
                var other = rec.cards.Where(c => c != "success").GroupBy(c => c).Select(k => $"{CardWord(k.Key)}: {k.Count()}").ToList();
                string s = other.Count == 0 ? L("Every card was a Success.", "Все карты — «Успех».", "כל הקלפים היו הצלחה.") : string.Join(" · ", other) + ".";
                foreach (var f in a.Attr("hist").Split('\n').Select(l => l.Split('|')).Where(f => f.Length > 3 && f[1] == m.ToString()))
                {
                    if (f[0] == "X")
                        s += " " + (f[3] == "" ? L($"{a.Name(f[2])} left Excalibur in its sheath.", $"{a.Name(f[2])} не стал использовать Экскалибур.", $"{a.Name(f[2])} השאיר את אקסקליבר בנדן.")
                                               : L($"{a.Name(f[2])} turned Excalibur on {a.Name(f[3])}'s card.", $"{a.Name(f[2])} применил Экскалибур к карте игрока {a.Name(f[3])}.", $"{a.Name(f[2])} הפעיל את אקסקליבר על הקלף של {a.Name(f[3])}."));
                    if (f[0] == "T")
                        s += " " + L($"The leader set {a.Name(f[3])}'s card aside.", $"Лидер отложил карту игрока {a.Name(f[3])}.", $"המנהיג הניח בצד את הקלף של {a.Name(f[3])}.");
                }
                if (m == 5 && a.Opt("messengers"))
                {
                    var all = a.QuestCards().SelectMany(q => q).ToList();
                    bool good = all.Count(c => c == "goodMsg") >= 3, evil = all.Count(c => c == "evilMsg") >= 2;
                    if (good && evil) s += " " + L("Both sides called for backup: nothing changed.", "Подмогу вызвали обе стороны: ничего не изменилось.", "שני הצדדים קראו לתגבורת: דבר לא השתנה.");
                    else if (good) s += " " + L("Good's messages took one Fail card away.", "Вести Добра убрали одну карту «Провал».", "המסרים של הטוב הסירו קלף כישלון אחד.");
                    else if (evil) s += " " + L("Evil's messages added one Fail card.", "Вести Зла добавили одну карту «Провал».", "המסרים של הרשע הוסיפו קלף כישלון אחד.");
                }
                if (me != null)
                    foreach (var e in a.Attr("saw:" + me).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':')).Where(x => x[0] == m.ToString()))
                        s += " " + L($"Only you know: {a.Name(e[1])} had played {CardWord(e[2])}.", $"Знаете только вы: {a.Name(e[1])} сыграл «{CardWord(e[2])}».", $"רק אתה יודע: {a.Name(e[1])} שיחק {CardWord(e[2])}.");
                return s;
            }

            // Every player holds the same set of cards; the ones this player may not play are shut.
            protected override UiNode?[] CardTiles(string played)
            {
                var tiles = new List<UiNode?> { CardTile("yes", "check", CardWord("success"), "success", played), CardTile("no", "x", CardWord("fail"), "fail", played) };
                if (a.Opt("sorcerers")) tiles.Add(CardTile("magic", "star", CardWord("magic"), "magic", played));
                if (a.Opt("rogueG")) tiles.Add(CardTile("yes", "res", CardWord("rogueSuccess"), "rogueSuccess", played));
                if (a.Opt("rogueE")) tiles.Add(CardTile("no", "spy", CardWord("rogueFail"), "rogueFail", played));
                if (a.Opt("messengers"))
                {
                    tiles.Add(CardTile("yes", "mail", CardWord("goodMsg"), "goodMsg", played));
                    tiles.Add(CardTile("no", "mail", CardWord("evilMsg"), "evilMsg", played));
                }
                return tiles.ToArray();
            }
            protected override UiNode CardMini(string card) => card switch
            {
                "magic" => B("rs-mini magic", null, Ic("star")),
                "rogueSuccess" => B("rs-mini yes", null, Ic("res")),
                "rogueFail" => B("rs-mini no", null, Ic("spy")),
                "goodMsg" => B("rs-mini yes", null, Ic("mail")),
                "evilMsg" => B("rs-mini no", null, Ic("mail")),
                _ => base.CardMini(card),
            };

            // With Excalibur or the Watch token in play a full team is not ready yet: the leader says who carries what.
            protected override UiNode? TeamExtras()
            {
                var team = a.Team;
                if (team.Count < a.TeamNeed(a.MissionNum) || (!a.Opt("excalibur") && !a.WatchInPlay)) return null;
                UiNode Row(string label, string action, string holder, IEnumerable<string> who)
                    => B("rs-give", null, Label(label), B("rs-opts", null,
                        who.Select(x => (UiNode?)Btn("rs-opt" + (x == holder ? " on" : ""), a.Name(x), action, new() { { "seat", x } })).ToArray()));
                var box = B("rs-gives");
                if (a.Opt("excalibur"))
                    box.Add(Row(L("Excalibur goes to", "Экскалибур получает", "אקסקליבר עובר אל"), nameof(AvalonGameFlow.GiveExcalibur), a.Excal, team.Where(x => x != a.Leader)));
                if (a.WatchInPlay)
                    box.Add(Row(L("The Watch token goes to", "Жетон слежки получает", "אסימון המעקב עובר אל"), nameof(AvalonGameFlow.GiveWatch), a.Watched, team));
                return box;
            }
            protected override string TeamBlocker() => a.Opt("excalibur") && a.Excal == ""
                ? L("Give Excalibur to a team member", "Отдайте Экскалибур участнику команды", "תן את אקסקליבר לחבר צוות")
                : L("Give the Watch token to a team member", "Отдайте жетон слежки участнику команды", "תן את אסימון המעקב לחבר צוות");

            private string CardHelp()
            {
                if (me == null) return "";
                var may = a.Cards(me);
                if (may.Count == 1 && may[0] == "fail") return L("Your character must play Fail on this quest.", "Ваш персонаж обязан сыграть «Провал» в этом квесте.", "הדמות שלך חייבת לשחק כישלון במסע הזה.");
                if (may.Count == 1 && a.IsSpy(me)) return L("Your character must play Success on this quest.", "Ваш персонаж обязан сыграть «Успех» в этом квесте.", "הדמות שלך חייבת לשחק הצלחה במסע הזה.");
                if (may.Contains("magic")) return L("Magic turns the quest's outcome around. Two Magic cards cancel out.", "«Магия» переворачивает исход квеста. Две «Магии» отменяют друг друга.", "קסם הופך את תוצאת המסע. שני קלפי קסם מבטלים זה את זה.");
                if (may.Contains("rogueSuccess") || may.Contains("rogueFail")) return L("A Rogue card counts as an ordinary one, and everyone will see that it was played.", "Карта Разбойника считается как обычная, и все увидят, что она сыграна.", "קלף נוכל נחשב כקלף רגיל, וכולם יראו שהוא שוחק.");
                if (may.Contains("goodMsg") || may.Contains("evilMsg")) return L($"A Message counts as an ordinary card and calls for backup on the fifth quest. You have {2 - a.MessagesBy(me)} left.", $"«Весть» считается как обычная карта и вызывает подмогу в пятом квесте. У вас осталось: {2 - a.MessagesBy(me)}.", $"מסר נחשב כקלף רגיל וקורא לתגבורת במסע החמישי. נשארו לך {2 - a.MessagesBy(me)}.");
                return L("Only Evil can choose Fail. Your choice stays secret.", "Провал могут выбрать только силы Зла. Ваш выбор останется в тайне.", "רק הרשע יכול לבחור כישלון. הבחירה שלך נשארת סודית.");
            }
            protected override string TileClass(string id) => id == a.Attr("revealed") ? "revealed" : "";
            protected override string Tx(string key) => key switch
            {
                "lobbyTitle" => L("Gather the Round Table", "Соберите Круглый стол", "כנסו את השולחן העגול"),
                "tapHint"    => L("Tap a finished quest to review the team & vote", "Нажмите на завершённый квест, чтобы увидеть команду и голоса", "הקש על מסע שהסתיים כדי לראות את הצוות וההצבעה"),
                "tapHint2"   => L("Tap a quest to review the team & vote", "Нажмите на квест, чтобы увидеть команду и голоса", "הקש על מסע כדי לראות את הצוות וההצבעה"),
                "missions"   => L("Quests", "Квесты", "מסעות"),
                "goesOn"     => L("The team sets out on the quest.", "Команда отправляется в квест.", "הצוות יוצא למסע."),
                "onMission"  => L("You are on the quest", "Вы в квесте", "אתה במסע"),
                "cardHelp"   => CardHelp(),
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
                "lunatic" => L("The Lunatic", "Безумец", "המטורף"),
                "brute" => L("The Brute", "Громила", "הבריון"),
                "revealer" => L("The Revealer", "Разоблачённый", "הנחשף"),
                "trickster" => L("The Trickster", "Плут", "התחמן"),
                "cleric" => L("The Cleric", "Клирик", "הכומר"),
                "troublemaker" => L("The Troublemaker", "Смутьян", "עושה הצרות"),
                "untrustworthy" => L("Untrustworthy Servant", "Ненадёжный слуга", "המשרת הלא אמין"),
                "lancelot" => L("Lancelot", "Ланселот", "לנסלוט"),
                "lancelotG" => L("Good Lancelot", "Добрый Ланселот", "לנסלוט הטוב"),
                "lancelotE" => L("Evil Lancelot", "Злой Ланселот", "לנסלוט הרשע"),
                "sorcerers" => L("Sorcerers", "Чародеи", "מכשפים"),
                "sorcererG" => L("Good Sorcerer", "Добрый Чародей", "המכשף הטוב"),
                "sorcererE" => L("Evil Sorcerer", "Злой Чародей", "המכשף הרשע"),
                "rogueG" => L("Good Rogue", "Добрый Разбойник", "הנוכל הטוב"),
                "rogueE" => L("Evil Rogue", "Злой Разбойник", "הנוכל הרשע"),
                "messengers" => L("Messengers", "Гонцы", "שליחים"),
                "seniorM" => L("Senior Messenger", "Старший Гонец", "השליח הבכיר"),
                "juniorM" => L("Junior Messenger", "Младший Гонец", "השליח הזוטר"),
                "evilM" => L("Evil Messenger", "Злой Гонец", "השליח הרשע"),
                "msgAssassin" => L("Assassin may name the Messengers", "Убийца может назвать Гонцов", "המתנקש יכול לנקוב בשליחים"),
                "excalibur" => L("Excalibur", "Экскалибур", "אקסקליבר"),
                "trapper" => L("The Trapper", "Ловец", "הלוכד"),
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
                "lunatic" => L("You are Evil, and you must fail every quest you go on.", "Вы на стороне Зла и обязаны проваливать каждый квест, в котором участвуете.", "אתה בצד הרשע, וחייב להכשיל כל מסע שאתה יוצא אליו."),
                "brute" => L("You are Evil. You may fail only the first three quests; on the fourth and fifth you must play Success.",
                             "Вы на стороне Зла. Провалить можно только первые три квеста; в четвёртом и пятом вы обязаны сыграть «Успех».",
                             "אתה בצד הרשע. מותר לך להכשיל רק את שלושת המסעות הראשונים; ברביעי ובחמישי עליך לשחק הצלחה."),
                "revealer" => L("You are Evil. After the second failed quest everyone learns who you are.", "Вы на стороне Зла. После второго проваленного квеста все узнают, кто вы.", "אתה בצד הרשע. אחרי המסע השני שנכשל כולם יגלו מי אתה."),
                "trickster" => L("You are Evil. When your loyalty is checked, you choose which side to show.", "Вы на стороне Зла. Когда проверяют вашу сторону, вы сами выбираете, какую показать.", "אתה בצד הרשע. כשבודקים את הנאמנות שלך, אתה בוחר איזה צד להראות."),
                "cleric" => L("You are Good. You know whether the first leader is Good or Evil.", "Вы на стороне Добра. Вы знаете, на чьей стороне первый лидер.", "אתה בצד הטוב. אתה יודע אם המנהיג הראשון טוב או רשע."),
                "troublemaker" => L("You are Good, but when your loyalty is checked you must show Evil.", "Вы на стороне Добра, но при проверке обязаны показать Зло.", "אתה בצד הטוב, אבל כשבודקים את הנאמנות שלך עליך להראות רשע."),
                "untrustworthy" => L("You are Good and you know the Assassin, but Merlin takes you for Evil. If three quests succeed, the Assassin may try to name you: if he is right, you join Evil and choose Merlin yourself.",
                                     "Вы на стороне Добра и знаете Убийцу, но Мерлин считает вас Злом. Если три квеста удадутся, Убийца попробует вас назвать: если угадает, вы переходите на сторону Зла и сами выбираете Мерлина.",
                                     "אתה בצד הטוב ומכיר את המתנקש, אבל מרלין חושב שאתה רשע. אם שלושה מסעות יצליחו, המתנקש ינסה לנקוב בשמך: אם צדק, אתה עובר לצד הרשע ובוחר את מרלין בעצמך."),
                "lancelot" or "lancelotG" or "lancelotE" => a.Lancelot switch
                {
                    "v1" => L("Two Lancelots, one Good and one Evil, who do not know each other. Before every quest an allegiance card is drawn: on a Switch the two secretly change sides, victory included. Evil knows the Evil Lancelot; he does not know them.",
                              "Два Ланселота, Добрый и Злой, не знают друг друга. Перед каждым квестом открывается карта верности: если это «Смена», оба тайно меняют сторону — вместе с условием победы. Зло знает Злого Ланселота, он их не знает.",
                              "שני לנסלוטים, טוב ורשע, שאינם מכירים זה את זה. לפני כל מסע נשלף קלף נאמנות: בקלף החלפה השניים מחליפים צד בסתר, כולל תנאי הניצחון. הרשע מכיר את לנסלוט הרשע; הוא אינו מכיר אותם."),
                    "v2" => L("Two Lancelots, one Good and one Evil, who do not know each other. The allegiance cards above the quests are known from the start: at a Switch quest the two secretly change sides, victory included. Whoever is Evil at the time must play Fail; whoever is Good, Success.",
                              "Два Ланселота, Добрый и Злой, не знают друг друга. Карты верности над квестами известны с самого начала: в квесте со «Сменой» оба тайно меняют сторону — вместе с условием победы. Кто в этот момент Зло — обязан играть «Провал», кто Добро — «Успех».",
                              "שני לנסלוטים, טוב ורשע, שאינם מכירים זה את זה. קלפי הנאמנות שמעל המסעות ידועים מההתחלה: במסע עם החלפה השניים מחליפים צד בסתר, כולל תנאי הניצחון. מי שרשע באותו רגע חייב לשחק כישלון; מי שטוב, הצלחה."),
                    _ => L("Two Lancelots, one Good and one Evil. They know each other, and which side the other is on.",
                           "Два Ланселота, Добрый и Злой. Они знают друг друга и то, кто на чьей стороне.",
                           "שני לנסלוטים, טוב ורשע. הם מכירים זה את זה ויודעים באיזה צד כל אחד."),
                },
                "sorcerers" or "sorcererG" or "sorcererE" => L("Two Sorcerers, one Good and one Evil, play Success or Magic: an odd number of Magic cards turns the quest's outcome around. The Evil Sorcerer cannot play Fail, and nobody is shown who he is - not Evil, not Merlin.",
                    "Два Чародея, Добрый и Злой, играют «Успех» или «Магию»: нечётное число «Магий» переворачивает исход квеста. Злой Чародей не может играть «Провал», и его не знает никто — ни Зло, ни Мерлин.",
                    "שני מכשפים, טוב ורשע, משחקים הצלחה או קסם: מספר אי-זוגי של קלפי קסם הופך את תוצאת המסע. המכשף הרשע אינו יכול לשחק כישלון, ואיש אינו יודע מי הוא - לא הרשע ולא מרלין."),
                "rogueG" => L("You are Good, and you can win alone: play Rogue Success on the third successful quest and on at least one earlier quest. Under the Watch token you cannot play it.",
                    "Вы на стороне Добра и можете победить в одиночку: сыграйте «Успех Разбойника» в третьем успешном квесте и хотя бы в одном до него. Под жетоном слежки сыграть его нельзя.",
                    "אתה בצד הטוב, ויכול לנצח לבדך: שחק הצלחת נוכל במסע המוצלח השלישי ובמסע אחד לפחות לפניו. תחת אסימון המעקב אי אפשר לשחק אותו."),
                "rogueE" => L("You are Evil, and nobody is shown who you are. You can win alone: play Rogue Fail on the third failed quest and on at least one earlier quest. Under the Watch token you cannot play it.",
                    "Вы на стороне Зла, и вас никто не знает. Вы можете победить в одиночку: сыграйте «Провал Разбойника» в третьем проваленном квесте и хотя бы в одном до него. Под жетоном слежки сыграть его нельзя.",
                    "אתה בצד הרשע, ואיש אינו יודע מי אתה. אתה יכול לנצח לבדך: שחק כישלון נוכל במסע הכושל השלישי ובמסע אחד לפחות לפניו. תחת אסימון המעקב אי אפשר לשחק אותו."),
                "messengers" or "seniorM" or "juniorM" or "evilM" => L("Three Messengers, two Good and one Evil, can play a Message instead of an ordinary card, twice a game each. On the fifth quest three Good Messages take one Fail away, and two Evil Messages add one. The Senior Messenger knows the Junior.",
                    "Три Гонца, два Добрых и один Злой, могут сыграть «Весть» вместо обычной карты, каждый дважды за игру. В пятом квесте три Вести Добра убирают один «Провал», а две Вести Зла добавляют один. Старший Гонец знает Младшего.",
                    "שלושה שליחים, שניים טובים ואחד רשע, יכולים לשחק מסר במקום קלף רגיל, כל אחד פעמיים במשחק. במסע החמישי שלושה מסרים טובים מסירים כישלון אחד, ושני מסרים רעים מוסיפים אחד. השליח הבכיר מכיר את הזוטר."),
                "msgAssassin" => L("After three successful quests the Assassin may name both Good Messengers instead of Merlin.", "После трёх успешных квестов Убийца может назвать не Мерлина, а обоих Добрых Гонцов.", "אחרי שלושה מסעות מוצלחים המתנקש יכול לנקוב בשני השליחים הטובים במקום במרלין."),
                "excalibur" => L("The leader gives Excalibur to a team member. Once the cards are played, its holder may make one other member's card its opposite, and sees what it was.",
                    "Лидер отдаёт Экскалибур участнику команды. Когда карты сыграны, его владелец может превратить карту одного из остальных в противоположную — и увидеть, какой она была.",
                    "המנהיג נותן את אקסקליבר לחבר צוות. אחרי שהקלפים שוחקו, המחזיק בו יכול להפוך קלף של חבר צוות אחר לקלף ההפוך, ולראות מה הוא היה."),
                "trapper" => L("Teams are one player bigger. Once the cards are played, the leader looks at one of them and sets it aside: it does not count.",
                    "Команды на одного игрока больше. Когда карты сыграны, лидер смотрит одну из них и откладывает её: она не считается.",
                    "הצוותים גדולים בשחקן אחד. אחרי שהקלפים שוחקו, המנהיג מסתכל באחד מהם ומניח אותו בצד: הוא אינו נספר."),
                "minion" => L("You are Evil. Fail quests without being caught, and help find Merlin.", "Вы на стороне Зла. Проваливайте квесты, не выдавая себя, и помогите найти Мерлина.", "אתה בצד הרשע. הכשל מסעות בלי להיתפס, ועזור למצוא את מרלין."),
                "lady" => L("After quests 2, 3 and 4 the holder picks a player, who passes them a loyalty card in secret; the token then goes to that player.",
                            "После 2-го, 3-го и 4-го квеста её владелец выбирает игрока, и тот тайно передаёт ему карту верности; затем жетон переходит к этому игроку.",
                            "אחרי המסעות 2, 3 ו-4 המחזיק בה בוחר שחקן, והוא מעביר לו בסתר קלף נאמנות; אחר כך האסימון עובר לאותו שחקן."),
                _ => L("You are Good. Find the agents of Evil by their votes and quests. Three successful quests win, if Merlin stays hidden.",
                       "Вы на стороне Добра. Вычислите агентов Зла по голосам и квестам. Три успешных квеста приносят победу, если Мерлин останется нераскрытым.",
                       "אתה בצד הטוב. זהה את סוכני הרשע לפי ההצבעות והמסעות. שלושה מסעות מוצלחים מביאים ניצחון, אם מרלין נשאר חסוי."),
            };
            private string Side(bool evil) => evil ? L("Evil", "Зло", "רשע") : L("Good", "Добро", "טוב");

            // What this viewer knows about the others: on the role card and on the "my role" sheet.
            private List<UiNode?> Known()
            {
                var k = new List<UiNode?>();
                if (me == null) return k;
                void Box(string what, string label, bool good = false)
                {
                    var who = occ.Where(x => a.Sees(me, x) == what).ToList();
                    if (who.Count > 0)
                        k.Add(B("rs-know" + (good ? " good" : ""), null, Label(label), B("rs-mates", null, who.Select(x => (UiNode?)Player(x)).ToArray())));
                }
                void Told(string label, List<(string id, bool evil)> list)
                {
                    if (list.Count > 0)
                        k.Add(B("rs-know", null, Label(label), B("rs-col", null, list.Select(x => (UiNode?)Line(x.id, false, null,
                            UiNode.T("rs-side " + (x.evil ? "rs-red" : "rs-teal"), Side(x.evil)))).ToArray())));
                }
                Box("evil", L("Agents of Evil you know", "Известные вам агенты Зла", "סוכני הרשע שידועים לך"));
                Box("merlin?", a.Opt("morgana") ? L("One is Merlin, the other Morgana", "Один из них — Мерлин, другой — Моргана", "אחד מהם מרלין, והשני מורגנה")
                                                : L("This is Merlin", "Это Мерлин", "זה מרלין"), true);
                Box("assassin", CharName("assassin"));
                Box("lancelotE", CharName("lancelotE"));
                Box("lancelotG", CharName("lancelotG"), true);
                Box("junior", CharName("juniorM"), true);
                Told(L("The first leader", "Первый лидер", "המנהיג הראשון"), a.ClericShown(me));
                Told(L("The Lady of the Lake showed you", "Владычица Озера показала вам", "גבירת האגם הראתה לך"), a.LadyShowed(me));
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

            // The Lancelots' allegiance cards, one per quest: no change, switch, or not drawn yet.
            private UiNode? Allegiance()
            {
                if (!a.LancelotSwitches) return null;
                var cards = a.Attr("alleg").Split(',', StringSplitOptions.RemoveEmptyEntries);
                var row = B("rs-alleg", null, Label(CharName("lancelot")));
                for (int q = 1; q <= 5; q++)
                    row.Add(B("rs-al" + (q > cards.Length ? " none" : cards[q - 1] == "S" ? " switch" : "") + (q == a.MissionNum ? " cur" : ""),
                              q > cards.Length ? "?" : cards[q - 1] == "S" ? "⇄" : "–"));
                return row;
            }

            protected override List<UiNode?> Header()
            {
                var h = base.Header();
                h.Insert(2, Allegiance());
                if (a.Opt("lady"))
                    h.Add(UiNode.T("rs-hint", CharName("lady") + ": " + a.Name(a.Attr("lady"))));
                if (a.Excal != "")
                    h.Add(UiNode.T("rs-hint", CharName("excalibur") + ": " + a.Name(a.Excal)));
                if (a.Watched != "")
                    h.Add(UiNode.T("rs-hint", L("Watch token", "Жетон слежки", "אסימון מעקב") + ": " + a.Name(a.Watched)));
                if (a.Attr("revealed") != "")
                    h.Add(UiNode.T("rs-hint rs-red", CharName("revealer") + ": " + a.Name(a.Attr("revealed"))));
                return h;
            }

            // ---- the waiting room: the host chooses the characters ----
            protected override UiNode? LobbyOptions()
            {
                int players = a.GameData.Players.Count(p => p.Type != PlayerTypeEnum.EMPTY_SEAT);
                string Of(int chosen, int max) => players < a.MinPlayers ? chosen.ToString() : L($"{chosen} of {max}", $"{chosen} из {max}", $"{chosen} מתוך {max}");
                UiNode? Chip(string name, string value, bool on, bool evil, string? text = null)
                {
                    string cls = "rs-opt" + (on ? " on" : "") + (evil ? " evil" : "");
                    if (host) return Btn(cls, text ?? CharName(name), "@option", new() { { "name", name }, { "value", value } });
                    return on ? UiNode.T(cls + " fixed", text ?? CharName(name)) : null;
                }
                UiNode? Toggle(string name, bool evil) => Chip(name, a.Opt(name) ? "0" : "1", a.Opt(name), evil);

                var good = B("rs-opts", null, UiNode.T("rs-opt on fixed", CharName("merlin")));
                foreach (var o in GoodOptions) good.Add(Toggle(o, false));
                good.Add(Toggle("lancelot", false));
                var evil = B("rs-opts", null, UiNode.T("rs-opt on fixed evil", CharName("assassin")));
                foreach (var o in EvilOptions) evil.Add(Toggle(o, true));
                if (a.Lancelot != "") evil.Add(UiNode.T("rs-opt on fixed evil", CharName("lancelotE")));
                if (a.Opt("sorcerers")) { good.Add(UiNode.T("rs-opt on fixed", CharName("sorcererG"))); evil.Add(UiNode.T("rs-opt on fixed evil", CharName("sorcererE"))); }
                if (a.Opt("messengers"))
                {
                    good.Add(UiNode.T("rs-opt on fixed", CharName("seniorM")), UiNode.T("rs-opt on fixed", CharName("juniorM")));
                    evil.Add(UiNode.T("rs-opt on fixed evil", CharName("evilM")));
                }

                var box = B("rs-optbox", null,
                    Label(Side(false) + " · " + Of(a.GoodChosen, players - SpyCount(players))), good,
                    Label(Side(true) + " · " + Of(a.EvilChosen, SpyCount(players))), evil);
                if (a.Lancelot != "")
                    box.Add(Label(CharName("lancelot")), B("rs-opts", null,
                        Chip("lancelot", "1", a.Lancelot == "1", false, L("Know each other", "Знают друг друга", "מכירים זה את זה")),
                        Chip("lancelot", "v1", a.Lancelot == "v1", false, L("Change sides: a card drawn each quest", "Меняют сторону: карта перед каждым квестом", "מחליפים צד: קלף לפני כל מסע")),
                        Chip("lancelot", "v2", a.Lancelot == "v2", false, L("Change sides: cards known in advance", "Меняют сторону: карты известны заранее", "מחליפים צד: הקלפים ידועים מראש"))));
                var modules = B("rs-opts");
                foreach (var m in Modules.Where(m => m != "msgAssassin" || a.Opt("messengers"))) modules.Add(Toggle(m, false));
                if (host || Modules.Any(a.Opt)) box.Add(Label(L("Modules", "Модули", "הרחבות")), modules);
                return box;
            }

            protected override string? StartBlocker(int players)
                => a.EvilChosen > SpyCount(players)
                    ? L($"Too many Evil characters for {players} players", $"Слишком много персонажей Зла для {players} игроков", $"יותר מדי דמויות רשע ל-{players} שחקנים")
                 : a.GoodChosen > players - SpyCount(players)
                    ? L($"Too many Good characters for {players} players", $"Слишком много персонажей Добра для {players} игроков", $"יותר מדי דמויות טוב ל-{players} שחקנים")
                 : null;

            // ---- the phases of its own ----
            protected override List<UiNode?>? PhaseScreen(string phase) => phase switch
            {
                "recruit" or "assassin" => Strike(phase == "recruit"),
                "excalibur" => ExcaliburScreen(),
                "trap" => TrapScreen(),
                "lady" => Lady(),
                "ladyPass" => LadyPass(),
                "ladySeen" => LadySeen(),
                _ => null,
            };

            // The Assassin's guess at the Untrustworthy Servant, then the strike at Merlin: one screen, two questions.
            private List<UiNode?> Strike(bool recruit)
            {
                bool mine = me != null && a.MayAim(me), pair = !recruit && a.Attr("aimMode") == "messengers";
                var aims = a.Attr("aim").Split(',', StringSplitOptions.RemoveEmptyEntries);
                string striker = a.Attr("striker"), was = a.Attr("recruit");
                bool ready = aims.Length == (pair ? 2 : 1);
                var ring = Ring(id => Player(id, aims.Contains(id) ? "aim" : "", false, aims.Contains(id) ? Mark(false) : null,
                                             mine && id != me ? nameof(AvalonGameFlow.Aim) : null),
                    B("rs-core", null,
                        UiNode.T("rs-h2 rs-red", recruit ? L("Who is the Untrustworthy Servant?", "Кто Ненадёжный слуга?", "מי המשרת הלא אמין?")
                                               : pair ? L("Who are the Messengers?", "Кто Гонцы?", "מי השליחים?") : L("Who is Merlin?", "Кто Мерлин?", "מי מרלין?")),
                        Ic("x", "rs-red rs-coreic")));
                string? told = was == "" ? null : was.EndsWith("=1")
                    ? L($"{a.Name(striker)} was the Untrustworthy Servant: now Evil, and the one to strike.", $"{a.Name(striker)} — Ненадёжный слуга: теперь на стороне Зла и сам наносит удар.", $"{a.Name(striker)} היה המשרת הלא אמין: עכשיו בצד הרשע, והוא זה שמכה.")
                    : L($"{a.Name(was.Split('=')[0])} is not the Untrustworthy Servant.", $"{a.Name(was.Split('=')[0])} — не Ненадёжный слуга.", $"{a.Name(was.Split('=')[0])} אינו המשרת הלא אמין.");
                // Where the host allowed it, the striker says first whom he is after: Merlin, or both Good Messengers.
                UiNode? modes = mine && !recruit && a.Opt("msgAssassin") ? B("rs-opts", null,
                    Btn("rs-opt evil" + (pair ? "" : " on"), CharName("merlin"), nameof(AvalonGameFlow.AimMode), new() { { "mode", "merlin" } }),
                    Btn("rs-opt evil" + (pair ? " on" : ""), L("Both Good Messengers", "Оба Добрых Гонца", "שני השליחים הטובים"), nameof(AvalonGameFlow.AimMode), new() { { "mode", "messengers" } })) : null;
                return new List<UiNode?>
                {
                    Top(), Track(),
                    Label(L("Three quests succeeded · Evil's last chance", "Три квеста удались · последний шанс Зла", "שלושה מסעות הצליחו · ההזדמנות האחרונה של הרשע")),
                    told == null ? null : UiNode.T("rs-hint rs-red", told),
                    modes,
                    ring,
                    mine ? Btn("rs-btn danger", recruit ? L("Recruit", "Завербовать", "גייס") : L("Assassinate", "Убить", "התנקש"),
                               !ready ? null : recruit ? nameof(AvalonGameFlow.Recruit) : nameof(AvalonGameFlow.Assassinate), null, !ready)
                         : B("rs-status", recruit ? L("The Assassin is guessing who the Untrustworthy Servant is.", "Убийца угадывает, кто Ненадёжный слуга.", "המתנקש מנחש מי המשרת הלא אמין.")
                                                  : L($"{a.Name(striker)} is choosing whom to strike.", $"{a.Name(striker)} выбирает жертву.", $"{a.Name(striker)} בוחר במי לפגוע.")),
                };
            }

            // The cards lie face down. Excalibur's holder may turn one other member's card into its opposite.
            private List<UiNode?> ExcaliburScreen()
            {
                string holder = a.Excal;
                var s = Header();
                if (me != holder)
                {
                    s.Add(B("rs-vote", null, Label(CharName("excalibur")), B("rs-row", null, Player(holder, "leader")),
                        UiNode.T("rs-p", L($"{a.Name(holder)} decides whether to make someone switch the card they played.",
                                           $"{a.Name(holder)} решает, заставить ли кого-то поменять сыгранную карту.",
                                           $"{a.Name(holder)} מחליט אם לגרום למישהו להחליף את הקלף ששיחק."))));
                    return s;
                }
                s.Add(B("rs-vote rs-excal", null, Label(CharName("excalibur")),
                    UiNode.T("rs-h1", L("Switch a card?", "Поменять карту?", "להחליף קלף?")),
                    UiNode.T("rs-p", L("Pick one team member: the card they played becomes its opposite, and you alone see what it was.",
                                       "Выберите участника команды: его карта станет противоположной, и только вы увидите, какой она была.",
                                       "בחר חבר צוות: הקלף ששיחק יהפוך לקלף ההפוך, ורק אתה תראה מה הוא היה.")),
                    B("rs-row", null, a.Team.Where(x => x != me).Select(x => (UiNode?)Player(x, "on", false, null, nameof(AvalonGameFlow.Excalibur))).ToArray())));
                s.Add(Btn("rs-btn", L("Leave the cards as they are", "Оставить карты как есть", "להשאיר את הקלפים כמו שהם"), nameof(AvalonGameFlow.Excalibur)));
                return s;
            }

            // The Trapper: the leader takes one played card out of the quest, and is the only one to see it.
            private List<UiNode?> TrapScreen()
            {
                string leader = a.Leader;
                var s = Header();
                if (me != leader)
                {
                    s.Add(B("rs-vote", null, Label(CharName("trapper")), B("rs-row", null, Player(leader, "leader", true)),
                        UiNode.T("rs-p", L($"{a.Name(leader)} is choosing which played card to set aside.",
                                           $"{a.Name(leader)} выбирает, какую сыгранную карту отложить.",
                                           $"{a.Name(leader)} בוחר איזה קלף ששוחק להניח בצד."))));
                    return s;
                }
                s.Add(B("rs-vote rs-trap", null, Label(CharName("trapper")),
                    UiNode.T("rs-h1", L("Set one card aside", "Отложите одну карту", "הנח קלף אחד בצד")),
                    UiNode.T("rs-p", L("Pick a team member: you alone see the card they played, and it will not count.",
                                       "Выберите участника команды: только вы увидите его карту, и она не будет считаться.",
                                       "בחר חבר צוות: רק אתה תראה את הקלף ששיחק, והוא לא ייספר.")),
                    B("rs-row", null, a.Team.Select(x => (UiNode?)Player(x, "on", false, null, nameof(AvalonGameFlow.Trap))).ToArray())));
                return s;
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
                    ? L("Choose a player: they will pass you their loyalty card, for your eyes only.", "Выберите игрока: он передаст вам карту верности, её увидите только вы.", "בחר שחקן: הוא יעביר לך את קלף הנאמנות שלו, לעיניך בלבד.")
                    : L($"{a.Name(holder)} is choosing whose loyalty to examine.", $"{a.Name(holder)} выбирает, чью сторону проверить.", $"{a.Name(holder)} בוחר את מי לבדוק.")));
                return s;
            }

            // The examined player passes a loyalty card. Nearly everyone has one card to pass; the screen is the same for all.
            private List<UiNode?> LadyPass()
            {
                string holder = a.Attr("lady"), target = a.Attr("ladyTarget");
                if (me != target)
                    return new List<UiNode?>
                    {
                        Top(),
                        B("rs-center", null, Label(CharName("lady")),
                            B("rs-row", null, Player(holder, "leader"), Player(target, "on")),
                            UiNode.T("rs-p", me == holder
                                ? L($"Waiting for {a.Name(target)} to pass you a loyalty card.", $"Ждём, пока {a.Name(target)} передаст вам карту верности.", $"ממתינים ש-{a.Name(target)} יעביר לך קלף נאמנות.")
                                : L($"{a.Name(holder)} is examining {a.Name(target)}'s loyalty. The token passes to {a.Name(target)}.",
                                    $"{a.Name(holder)} проверяет сторону игрока {a.Name(target)}. Жетон переходит к {a.Name(target)}.",
                                    $"{a.Name(holder)} בודק את הנאמנות של {a.Name(target)}. האסימון עובר אל {a.Name(target)}."))),
                    };
                string rule = a.PassRule(target);
                return new List<UiNode?>
                {
                    Top(),
                    B("rs-vote", null, Label(CharName("lady")),
                        UiNode.T("rs-h1", L("Pass your loyalty card", "Передайте карту верности", "העבר את קלף הנאמנות שלך")),
                        UiNode.T("rs-p", L($"Only {a.Name(holder)} will see it.", $"Её увидит только {a.Name(holder)}.", $"רק {a.Name(holder)} יראה אותו."))),
                    B("rs-pair cards", null,
                        Tile("yes", "res", Side(false), nameof(AvalonGameFlow.LadyPass), "card", "good", false, false, rule == "evil"),
                        Tile("no", "spy", Side(true), nameof(AvalonGameFlow.LadyPass), "card", "evil", false, false, rule == "good")),
                    UiNode.T("rs-foot-note", rule == "any" ? L("The Trickster chooses which card to pass.", "Плут сам выбирает, какую карту передать.", "התחמן בוחר איזה קלף להעביר.")
                        : a.Char(target) == "troublemaker" ? L("The Troublemaker must pass the Evil card.", "Смутьян обязан передать карту Зла.", "עושה הצרות חייב להעביר את קלף הרשע.")
                        : L("You pass the card of your side.", "Вы передаёте карту своей стороны.", "אתה מעביר את הקלף של הצד שלך.")),
                };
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
                            UiNode.T("rs-p", L($"{a.Name(holder)} is looking at {a.Name(target)}'s loyalty card. The token passes to {a.Name(target)}.",
                                               $"{a.Name(holder)} смотрит карту верности игрока {a.Name(target)}. Жетон переходит к {a.Name(target)}.",
                                               $"{a.Name(holder)} מסתכל בקלף הנאמנות של {a.Name(target)}. האסימון עובר אל {a.Name(target)}."))),
                    };
                bool evil = a.LadyShowed(holder).Last().evil;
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
                bool evilWon = a.Attr("winnerRole") == "spy", recruited = a.Attr("recruit").EndsWith("=1");
                string colour = evilWon ? "rs-red" : "rs-teal", striker = a.Name(a.Attr("striker"));
                string aim = string.Join(", ", a.Attr("aim").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => a.Name(x)));
                string rogue = a.Attr("winReason") == "rogue" ? a.Name(a.Attr("winnerIds")) : "";
                string reason = a.Attr("winReason") switch
                {
                    "rogue" => evilWon ? L("The third failed quest, and a Rogue Fail on it", "Третий проваленный квест, и в нём «Провал Разбойника»", "המסע הכושל השלישי, ובו כישלון נוכל")
                                       : L("The third successful quest, and a Rogue Success on it", "Третий успешный квест, и в нём «Успех Разбойника»", "המסע המוצלח השלישי, ובו הצלחת נוכל"),
                    "messengers" => L($"The Assassin found both Good Messengers: {aim}", $"Убийца нашёл обоих Добрых Гонцов: {aim}", $"המתנקש מצא את שני השליחים הטובים: {aim}"),
                    "merlin" when recruited => L($"{striker}, recruited by Evil, found Merlin: {aim}", $"{striker}, завербованный Злом, нашёл Мерлина: {aim}", $"{striker}, שגויס לרשע, מצא את מרלין: {aim}"),
                    "merlin" => L($"The Assassin found Merlin: {aim}", $"Убийца нашёл Мерлина: {aim}", $"המתנקש מצא את מרלין: {aim}"),
                    "rejects" => L("5 teams rejected", "Отклонено команд: 5", "5 צוותים נדחו"),
                    _ when evilWon => L("3 quests failed", "Провалено квестов: 3", "3 מסעות נכשלו"),
                    _ => aim == "" ? L("3 quests succeeded", "Выполнено квестов: 3", "3 מסעות הצליחו")
                                   : L($"{striker} struck {aim} — a miss", $"{striker} выбрал: {aim} — мимо", $"{striker} פגע ב-{aim} — החטאה"),
                };
                string title = rogue != "" ? L($"{rogue} wins alone", $"{rogue} побеждает в одиночку", $"{rogue} מנצח לבדו")
                             : evilWon ? L("Evil wins", "Зло побеждает", "הרשע מנצח") : L("Good wins", "Добро побеждает", "הטוב מנצח");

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
                        UiNode.T("rs-big " + colour, title),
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
                    Entry("merlin", false));
                foreach (var o in GoodOptions.Where(a.Opt)) sheet.Add(Entry(o, false));
                sheet.Add(Entry("assassin", true));
                foreach (var o in EvilOptions.Where(a.Opt)) sheet.Add(Entry(o, true));
                if (a.Lancelot != "") sheet.Add(Entry("lancelot", false));
                foreach (var m in Modules.Where(m => m != "msgAssassin" && a.Opt(m))) sheet.Add(Entry(m, false));
                sheet.Add(Entry("servant", false), Entry("minion", true),
                    Btn("rs-btn", L("Games list", "Список игр", "רשימת המשחקים"), "@back"));
                return B("rs-pop", null, sheet).SetId("info");
            }
        }
    }
}
