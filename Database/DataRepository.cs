using MG.Server.BL;
using MG.Server.Entities;
using MG.Server.GameFlows;
using MG.Server.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MG.Server.Database
{
    public class DataRepository
    {
        public IHubContext<NotificationHub> Hub;
        public List<UserData> Users;
        // Never changed in place once the server runs: AddGame / RemoveGame put a new list in its
        // place, so a reader walking the list while a game is created or deleted sees a whole list.
        public List<GameData> Games;

        public void AddGame(GameData game) { lock (_sync) Games = new List<GameData>(Games) { game }; }
        public void RemoveGame(GameData game) { lock (_sync) Games = Games.Where(g => g != game).ToList(); }

        public static DataRepository Singleton;

        private readonly IDbContextFactory<AppDbContext> _dbFactory;

        // (C4/H3) Guards the in-memory collections and the persistence round-trips so that
        // concurrent SignalR callbacks and AI timer ticks can't corrupt state mid-serialize.
        private readonly object _sync = new();

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            ReferenceHandler = ReferenceHandler.IgnoreCycles,
            MaxDepth = 64
        };

        public DataRepository(IHubContext<NotificationHub> hub, IDbContextFactory<AppDbContext> dbFactory)
        {
            _dbFactory = dbFactory;
            Users = new List<UserData>();
            Games = new List<GameData>();
            Hub = hub;

            DataRepository.Singleton = this;

            using (var db = _dbFactory.CreateDbContext())
            {
                db.Database.EnsureCreated();
            }

            LoadInternal();
        }

        // ------------------------------------------------------------------------------------
        // BROADCAST ROUTING. These used to be Clients.All, which meant every connected client
        // received the FULL GameData of every game on every action — a player in a Tic-Tac-Toe
        // game parsed and mark-and-sweep-diffed a ~200 KB Small World payload for a game they
        // were not in. Cost scaled with (clients x active games), nearly all of it discarded by
        // the `if (data.id !== this.gameId) return` guard on the client.
        //
        // Now there are two audiences, and a connection joins one of them explicitly:
        //   * GAME group  ("game:<id>") — the connections currently VIEWING that game, i.e. the
        //     game-play and game-setup views. Seated players AND spectators; membership means
        //     "has this game open", not "owns a seat".
        //   * LOBBY group ("lobby")     — the connections sitting on the games list.
        // Joined via NotificationHub.WatchGame / WatchLobby; see SignalrService on the client.
        // ------------------------------------------------------------------------------------

        /// <summary>SignalR group carrying one game's full state.</summary>
        internal static string GameGroup(string gameId) => "game:" + gameId;

        /// <summary>SignalR group carrying "the games list changed" pings.</summary>
        internal const string LobbyGroup = "lobby";

        internal async Task HubGameUpdated(GameData game)
        {
            game.GameFlow?.RefreshNow();   // the "what now" line of each seat, for this state of the game
            await SaveGame(game);

            // FAST PATH — nothing to hide (12 of 14 games). One shared payload, zero copies:
            // exactly what this did before redaction existed.
            var flow = game.GameFlow;
            if (flow == null || !flow.PerViewer)
            {
                await Hub.Clients.Group(GameGroup(game.Id)).SendAsync("GameUpdated", game);
                return;
            }

            // REDACTED PATH — Resistance / One Night Werewolf. Roles and cards live in
            // Attributes, and each seat's panel spells its own secret out in words, so a single
            // shared payload means anyone reading the socket sees the whole game. Build one view
            // per DISTINCT WATCHING USER (not per connection — two tabs of the same account get
            // the same view, and the group handles the fan-out).
            //
            // If nobody is watching, this sends nothing at all.
            // A 2D game goes the same way for another reason: its screen is written in the
            // viewer's own language.
            foreach (var userId in NotificationHub.WatcherUserIds(game.Id))
            {
                await Hub.Clients.Group(NotificationHub.GameUserGroup(game.Id, userId))
                                 .SendAsync("GameUpdated", ViewFor(game, userId));
            }
        }

        /// <summary>
        /// The game as ONE viewer may see it: secrets of other seats removed, and for a 2D game
        /// the screen built for this viewer in their language. Used by the SignalR push and by
        /// the REST fetch alike, so the two can never disagree.
        /// An unknown or signed-out viewer holds no seat and reads English.
        /// </summary>
        internal GameData ViewFor(GameData game, string? userId)
        {
            var flow = game.GameFlow;
            if (flow == null || !flow.PerViewer) return game;

            var view = game.DeepCopy();          // private copy; RedactFor mutates it
            flow.RedactView(view, userId);
            if (flow.Is2D)
            {
                view.Css = flow.Css;
                view.Screen = flow.Screen2D(userId, LangOf(userId));
            }
            return view;
        }

        internal string LangOf(string? userId)
            => Users.Find(u => u.Id == userId)?.Lang ?? "en";

        internal async Task HubGamesUpdated(GameData game)
        {
            await Hub.Clients.Group(LobbyGroup).SendAsync("GamesUpdated", game.Id);
        }

        internal async Task HubGameDeleted(string gameId)
        {
            DeleteStoredGame(gameId);
            // Both audiences: the lobby drops it from the list, and anyone with the game still
            // open has to be kicked back to the list. A connection in both groups (only possible
            // transiently, mid-navigation) may get this twice — both client handlers are
            // idempotent (navigate / refetch), so a duplicate is harmless.
            await Hub.Clients.Groups(new[] { LobbyGroup, GameGroup(gameId) })
                             .SendAsync("GameDeleted", gameId);
        }

        private void LoadInternal()
        {
            lock (_sync)
            {
                using var db = _dbFactory.CreateDbContext();

                // rowid order is the order the rows were first written, so the games come back in
                // the order they were created - the order the games list shows them in.
                var rows = db.Store.FromSqlRaw("SELECT * FROM Store ORDER BY rowid").AsNoTracking().ToList();

                foreach (var row in rows)
                {
                    if (row.Key == UsersKey)
                    {
                        Users = JsonSerializer.Deserialize<List<UserData>>(row.Json, JsonOpts)!;
                    }
                    else if (row.Key.StartsWith(GamePrefix, StringComparison.Ordinal))
                    {
                        try
                        {
                            Games.Add(JsonSerializer.Deserialize<GameData>(row.Json, JsonOpts)!);
                        }
                        catch (Exception ex)
                        {
                            // One unreadable game must not take every other game down with it.
                            Console.WriteLine($"DataRepository.Load: skipping '{row.Key}': {ex.Message}");
                        }
                    }
                }

                // Rebuild runtime-only state that is [JsonIgnore]'d: the GameFlow behaviour
                // object and the AI agent timers for games that are mid-play.
                foreach (var game in Games)
                {
                    AttachGameFlow(game);

                    if (game.GameStatus == GameStatusEnum.PLAY)
                    {
                        foreach (var player in game.Players)
                        {
                            if (player.Type == PlayerTypeEnum.AI)
                            {
                                player.AIAgent = new AIAgent(game, player);
                            }
                        }
                    }
                }
            }
        }

        private static void AttachGameFlow(GameData game)
        {
            switch (game.GameType)
            {
                case GameTypeEnum.TIK_TAK_TOE:
                    game.GameFlow = new TikTakToeGameFlow(game);
                    break;
                case GameTypeEnum.CHESS:
                    game.GameFlow = new ChessGameFlow(game);
                    break;
                case GameTypeEnum.DND:
                    game.GameFlow = new DnDGameFlow(game);
                    break;
                case GameTypeEnum.GOMOKU:
                    game.GameFlow = new GomokuGameFlow(game);
                    break;
                case GameTypeEnum.REVERSI:
                    game.GameFlow = new ReversiGameFlow(game);
                    break;
                case GameTypeEnum.CHECKERS:
                    game.GameFlow = new CheckersGameFlow(game);
                    break;
                case GameTypeEnum.DURAK:
                    game.GameFlow = new DurakGameFlow(game);
                    break;
                case GameTypeEnum.RESISTANCE:
                    game.GameFlow = new ResistanceGameFlow(game);
                    break;
                case GameTypeEnum.AVALON:
                    game.GameFlow = new AvalonGameFlow(game);
                    break;
                case GameTypeEnum.DEMO:
                    game.GameFlow = new DemoGameFlow(game);
                    break;
                case GameTypeEnum.SPLENDOR:
                    game.GameFlow = new SplendorGameFlow(game);
                    break;
                case GameTypeEnum.CARCASSONNE:
                    game.GameFlow = new CarcassonneGameFlow(game);
                    break;
                case GameTypeEnum.CATAN:
                    game.GameFlow = new CatanGameFlow(game);
                    break;
                case GameTypeEnum.ONE_NIGHT_WEREWOLF:
                    game.GameFlow = new OneNightWerewolfGameFlow(game);
                    break;
                case GameTypeEnum.SMALL_WORLD:
                    game.GameFlow = new SmallWorldGameFlow(game);
                    break;
            }
        }

        // ------------------------------------------------------------------------------------
        // PERSISTENCE. The Store table holds JSON documents: one row for the users list
        // ("users") and one row per game ("game:<id>"). A move writes only its own game's row,
        // so the cost of an action does not depend on how many games the store holds.
        // ------------------------------------------------------------------------------------
        private const string UsersKey = "users";
        private const string GamePrefix = "game:";

        public Task SaveUsers()
        {
            lock (_sync) Write(UsersKey, JsonSerializer.Serialize(Users, JsonOpts));
            return Task.CompletedTask;
        }

        public Task SaveGame(GameData game)
        {
            lock (_sync)
            {
                // Only games still in the list are stored: a save that arrives after the game was
                // deleted (an AI turn that was already running) must not bring its row back.
                if (Games.Contains(game))
                    Write(GamePrefix + game.Id, JsonSerializer.Serialize(game, JsonOpts));
            }
            return Task.CompletedTask;
        }

        private void DeleteStoredGame(string gameId)
        {
            lock (_sync)
            {
                using var db = _dbFactory.CreateDbContext();
                var key = GamePrefix + gameId;
                db.Store.Where(x => x.Key == key).ExecuteDelete();
            }
        }

        private void Write(string key, string json)
        {
            try
            {
                using var db = _dbFactory.CreateDbContext();
                var row = db.Store.FirstOrDefault(x => x.Key == key);
                if (row == null) db.Store.Add(new StoreRecord { Key = key, Json = json });
                else row.Json = json;
                db.SaveChanges();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"DataRepository: saving '{key}' failed: " + ex);
            }
        }
    }
}
