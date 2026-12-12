using System;
using System.Linq;
using MG.Server.Controllers;
using MG.Server.Entities;

namespace MG.Server.GameFlows
{
    // =====================================================================================
    // DEMO — a living reference for building on this platform.  This is NOT a playable game:
    // it never ends and keeps no score.  Instead it shows, in one place, the two things you
    // need to build any game here:
    //
    //   1) HOW TO ADD ITEMS to every zone of the scene:
    //        • the shared BOARD            -> addItem(asset)
    //        • a player's HAND             -> addItemToPlayerHand(seat, asset)
    //        • a player's personal TABLE   -> addItemToPlayerTable(seat, asset)
    //        • the on-screen CONTROL PANEL -> seat.Screen = a UiNode tree (see BuildScreens below).
    //                                          The client renders it verbatim; no client code.
    //
    //   2) HOW TO ADD INTERACTION to items:
    //        • click a 3D item            -> item.AddAction(Method)  +  a [GameAction] method
    //        • a control-panel button     -> executeActionArgs(...)  ->  Arg(data,"key")
    //
    // ARCHITECTURE IN ONE PARAGRAPH: the server is authoritative.  A game is a subclass of
    // BaseGameFlow that builds a tree of ItemData (the scene) and mutates GameData.Attributes
    // (your state).  After every action the base broadcasts the whole GameData to all clients,
    // and the Angular client just RENDERS it with Three.js — there is NO game-specific code on
    // the client at all, panels included.  Actions travel client -> server over SignalR and
    // are dispatched by name, but ONLY to methods marked [GameAction] (a security allow-list).
    //
    // TO ADD A BRAND-NEW GAME you touch four places (grep for "DEMO" to see them all):
    //    A) Entities/GameData.cs .......... add a const to GameTypeEnum
    //    B) GameFlows/BaseGameFlow.cs ...... add a line to GameCatalog() (this is what puts the
    //                                        button in the client's "Create a game" list) and a
    //                                        case to CreateGame() and to PrettyName()
    //    C) Database/DataRepository.cs ..... add a case to AttachGameFlow() (so saved games reload)
    //    D) GameContent/games/<name>/ ...... drop the art in; flows emit RELATIVE paths
    // ...then write a *GameFlow.cs like this one.  NO CLIENT FILE IS TOUCHED — the old step "add
    // a create button to games-list.component.html" is long gone; the catalog drives that list.
    // =====================================================================================
    public class DemoGameFlow : FreeMoveGameFlow
    {
        // ---------------------------------------------------------------------------------
        // ASSETS.  An asset is a REUSABLE definition of "what a thing looks like" (a model, an
        // image, a piece of text, a sound, or a procedural shape).  You register each asset once
        // (addAsset) and then create as many ITEMS from it as you like.  Asset keys are content-
        // derived and de-duplicated, so re-adding the same asset is harmless.
        //
        // The asset TYPES available (see Entities/AssetData.cs):
        //   TokenAssetData(front[,back]) - a thin textured card/tile (a .webp image under GameContent/games)
        //   ObjectAssetData(url)         - a 3D model: a meshopt-compressed .glb (.obj / .stl load too)
        //   Text3dAssetData(text)        - 3D text (default text; override per item with SetText)
        //   CylinderAssetData(key)       - a procedural round disc (no image needed) — tint per item
        //   ArrowAssetData(key)          - a procedural flat arrow
        //   SoundAssetData(url)          - an mp3 you can play on demand
        //   DieAssetData(key)            - a procedural numbered die
        // ---------------------------------------------------------------------------------
        internal class Assets
        {
            internal static AssetData TEXT  = new Text3dAssetData("demo");                 // captions
            internal static AssetData DISC  = new CylinderAssetData("demo");               // procedural, no file
            internal static AssetData MODEL = new ObjectAssetData("ticktacktoe/x.glb");    // a 3D model file
            internal static AssetData CARD  = new TokenAssetData("common/back/red-56.webp", // an image card, with a
                                                                 "common/back/red-56.webp");// separate back face
            // Three real playing cards, each with a proper BACK. Dropped into a panel as "item3d"
            // items with an "owner" attribute, they demonstrate the whole hand mechanic: the owner
            // sees the face, every other player sees the red back.
            internal static AssetData CARD_A = new TokenAssetData("common/PNG-cards/ace_of_spades.webp", "common/back/red-56.webp");
            internal static AssetData CARD_B = new TokenAssetData("common/PNG-cards/10_of_hearts.webp", "common/back/red-56.webp");
            internal static AssetData CARD_C = new TokenAssetData("common/PNG-cards/7_of_clubs.webp", "common/back/red-56.webp");
            internal static AssetData BEEP  = new SoundAssetData("ticktacktoe/beep.mp3");  // a short sound (ONCE)
            internal static AssetData MUSIC = new SoundAssetData("dnd/deutschland.mp3");   // a track to LOOP
            internal static AssetData DIE   = new DieAssetData("demo");                    // procedural numbered die
            internal static AssetData BTN   = new ButtonAssetData("demo");                  // real 3D button; item.Text = label
            internal static AssetData PNL   = new PanelAssetData("demo");                   // a uikit UI panel, carried by an item
            internal static AssetData ARROW = new ArrowAssetData("demo");                  // procedural flat arrow
            internal static AssetData BLOCK = new TextBlockAssetData("demo");              // billboard text block
            internal static AssetData HERO  = new ObjectAssetData("heroes/glTF/Warrior.glb"); // a RIGGED model (has animation clips)
        }

        // A colour palette for the "spawn a disc" panel demo. NOTE the format quirk you must know:
        //   • CYLINDER/model "tint"  wants "0xRRGGBB"  (parsed as a hex number on the client)
        //   • TEXT3D       "textColor" wants "RRGGBB"  (bare hex, no 0x)
        private static readonly string[] TINTS = { "0xE03131", "0x22C55E", "0x2563EB", "0xF59E0B", "0x9333EA" };

        // Read a value posted by a control-panel button (args), falling back to a clicked item's
        // attribute. This is THE helper that lets HTML-panel buttons drive server actions.
        private static string Arg(ExecuteActionData d, string key)
            => d.args != null && d.args.TryGetValue(key, out var v) ? v : (d.Item?.GetStringAttribute(key) ?? "");

        public DemoGameFlow(GameData gameData) : base(gameData)
        {
            gameData.GameType = GameTypeEnum.DEMO;
        }

        // Let a single person open the demo alone (a real game would require all its seats).
        public override int MinPlayers => 1;

        // =============================== lifecycle ===============================
        // Create() runs ONCE when the game is created. Register assets, define the seats, and
        // place the spectator ("observer") camera. Do NOT build the playable scene here — that's
        // StartGame()'s job (Create's seats/observer survive; the scene is (re)built on start).
        protected override Task Create()
        {
            addAsset(Assets.TEXT);
            addAsset(Assets.DISC);
            addAsset(Assets.MODEL);
            addAsset(Assets.CARD);
            addAsset(Assets.CARD_A);
            addAsset(Assets.CARD_B);
            addAsset(Assets.CARD_C);
            addAsset(Assets.BEEP);
            addAsset(Assets.MUSIC);
            addAsset(Assets.DIE);
            addAsset(Assets.BTN);
            addAsset(Assets.PNL);
            addAsset(Assets.ARROW);
            addAsset(Assets.BLOCK);
            addAsset(Assets.HERO);

            // Where a spectator (no seat) looks from.
            GameData.Observer.Position.Set(0, 9, 10);

            // Two seats. A seat starts as EMPTY_SEAT; a human/AI claims it on the setup screen.
            // Each seat gets a camera position (where that player looks from) and an avatar
            // position (where their figure/hand sits). We tag a "type" so we can find them later.
            new PlayerData(this.GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }
                .AddAttribute("type", "a").SetCameraPosition(0, 3, 9).SetAvatarPosition(0, 1, 8);
            new PlayerData(this.GameData) { Type = PlayerTypeEnum.EMPTY_SEAT }
                .AddAttribute("type", "b").SetCameraPosition(0, 3, -9).SetAvatarPosition(0, 1, -8);

            return Task.CompletedTask;
        }

        // Setup() resets to a clean pre-start state. The base already wipes the table/hands and
        // clears Attributes before calling this, so most games leave it empty.
        protected override Task Setup() => Task.CompletedTask;

        // StartGame() builds the scene the moment the game starts. Here we lay out one example of
        // everything. In a real game you'd deal cards / place pieces instead.
        protected override Task StartGame()
        {
            // ===== ISOLATED FOR THE HOLDER WORK =====================================
            // The demo normally shows every capability at once, which buries whatever is being
            // worked on. Everything except the holders is commented out so the scene contains
            // ONLY the feature under development. Un-comment a line to bring that part back —
            // the methods are all still here, untouched.
            BuildHolders();            // 7) HOLDERS: items attached to the camera / to a seat's figure
            advanceNextTurn();         // 1) turn state only (sets whose turn it is; draws nothing)

            // BuildBoardItems();      // 1) clickable disc / model / card / seat-private item on the board
            // BuildPlayerZones();     // 2) items in each seat's player.Hand and player.Table zones
            // BuildAssetGallery();    // 6) die, arrow, billboard text block, rigged model, music
            // BuildMoveDemo();        // 5) "select a piece, then click the mat" movement system
            // BuildDragDemo();        // 4) item-onto-item interaction (click source, then target)
            // RefreshTurnArea();      // 1) whose-turn caption + a token only the current seat may click
            // BuildScreens();         // the UiNode control panel (right dock) + the world panel
            // ========================================================================
            return Task.CompletedTask;
        }

        // The control panel, as server-described UI. The client renders these nodes verbatim and
        // sends button actions back — no panel logic on the client.
        private void BuildScreens()
        {
            GameData.Attributes["panelMode"] = "side";   // dock on the right, keep the 3D scene visible
            var colors = new List<UiOption> {
                new("random colour", ""), new("red", "0xE03131"), new("green", "0x22C55E"),
                new("blue", "0x2563EB"), new("amber", "0xF59E0B"), new("purple", "0x9333EA")
            };
            foreach (var seat in GameData.Players)
            {
                if (seat.Type == PlayerTypeEnum.EMPTY_SEAT) { seat.Screen = null; continue; }

                // ---- a WORLD-ANCHORED panel ------------------------------------------------
                // Everything above docks to the edge of the viewer's own view and follows their
                // camera. This one instead STANDS IN THE SCENE: the camera orbits around it, and
                // because it is an ordinary scene object it is the only kind of panel another
                // player's client could ever draw. That is the shape a visible hand of cards takes.
                //
                // Placed per seat, in front of that seat and turned to face it — exactly the
                // computation a card game wants for "my hand, on the table, where everyone can
                // see the backs".
                var av = seat.Avatar?.Position ?? new V3(0, 1, 8);
                var len = Math.Sqrt(av.X * av.X + av.Z * av.Z);
                var k = len > 0.001 ? (len - 1.4) / len : 0;                   // pull it in off the seat
                var at = new V3(av.X * k, 1.7, av.Z * k);
                var yaw = Math.Atan2(av.X, av.Z) * 180 / Math.PI;              // turn to face the seat

                seat.Screen = new List<UiNode>
                {
                    UiNode.PanelAt(at, new V3(-12, yaw, 0), 2.2, "public",
                        UiNode.Title("🌍 World panel"),
                        UiNode.Text_("Anchored in the SCENE, not in your view.", "8aa0c0", 13),
                        UiNode.Note("Orbit the camera: this one stays put while the panel on the right follows you. "
                                  + "It is marked public, so it is the anchor another player could see."),
                        UiNode.Row(UiNode.Button("🎵 Play", nameof(PlayMusic)),
                                   UiNode.Button("⏹ Stop", nameof(StopMusic))),
                        // ---- REAL 3D ITEMS IN A PANEL ("item3d") ----------------------------
                        // Not thumbnails: actual geometry, laid out by the panel's flexbox, and it
                        // scrolls and clips with the panel. Each card carries owner = this seat, so
                        // THIS player sees the face and everybody else sees the red back — which is
                        // the whole hand-of-cards mechanic, with no player.Hand zone involved.
                        UiNode.Text_("A hand, as panel items:", "8aa0c0", 13),
                        UiNode.Row(
                            UiNode.Item3d(panelItem(Assets.CARD_A).AddAttribute("owner", seat.Id), 90),
                            UiNode.Item3d(panelItem(Assets.CARD_B).AddAttribute("owner", seat.Id), 90),
                            UiNode.Item3d(panelItem(Assets.CARD_C).AddAttribute("owner", seat.Id), 90))),

                    UiNode.Title("🧪 Demo panel"),
                    UiNode.Text_("Spawn a disc on the board", "8aa0c0", 13),
                    UiNode.Select("color", colors),
                    UiNode.Row(
                        UiNode.Button("➕ Spawn disc", nameof(PanelSpawn), gather: new() { "color" }),
                        UiNode.Button("🗑 Clear spawned", nameof(PanelClear))),
                    UiNode.Text_("Music (looping sound)", "8aa0c0", 13),
                    UiNode.Row(UiNode.Button("🎵 Play", nameof(PlayMusic)), UiNode.Button("⏹ Stop", nameof(StopMusic))),
                    UiNode.Text_("Turn / end", "8aa0c0", 13),
                    UiNode.Row(UiNode.Button("⏭ End turn", nameof(EndTurn)),
                               UiNode.Button("🏁 End game", nameof(EndDemo), confirm: "End the demo?")),
                };
            }
        }

        // ============================================================================
        // 7) HOLDERS  (ItemData.Anchor)  — the generic replacement for player.Hand / player.Table
        // ============================================================================
        // A holder is just an item with no asset (so it draws nothing) that carries other items,
        // plus an ANCHOR saying where it hangs. The client parents it there and applies each
        // child's transform — and does NOTHING else. It never measures, arranges or scales to fit,
        // so a holder cannot reflow: no flicker when the camera turns, no resize when an item
        // changes. YOU place every child, in the holder's own coordinates.
        // ---- the holder's placement, per seat, held ENTIRELY on the server -------------------
        // The player changes these by clicking items in the tray (see the control rows below); the
        // client never decides any of it. Offsets are stored in HUNDREDTHS as integers so there is
        // no decimal-separator/culture question in an attribute string.
        private string HudAnchorOf(string seatId)
            => GameData.Attributes.GetValueOrDefault("hudAnchor:" + seatId, ItemAnchorEnum.CAMERA);
        private string HudSideOf(string seatId)
            => GameData.Attributes.GetValueOrDefault("hudSide:" + seatId, "center");
        private int HudOff(string seatId, string axis)
            => int.TryParse(GameData.Attributes.GetValueOrDefault($"hud{axis}:{seatId}", "0"), out var v) ? v : 0;

        /// <summary>
        /// Where the tray itself sits. The SIDE offsets are camera-space approximations of the edges
        /// of the view: docking exactly to a screen edge needs the viewport, which is the only thing
        /// the client legitimately knows — so these are numbers to taste, not a layout algorithm.
        /// </summary>
        private V3 HudHolderPos(string seatId)
        {
            var anchor = HudAnchorOf(seatId);
            double x = 0, y = 0, z = 0;

            if (anchor == ItemAnchorEnum.CAMERA || anchor == ItemAnchorEnum.HAND)
            {
                switch (HudSideOf(seatId))
                {
                    case "left":   x = -0.62; break;
                    case "right":  x =  0.62; break;
                    case "top":    y =  0.40; break;
                    case "bottom": y = -0.34; break;
                    // "center" leaves it where the children were authored
                }
            }
            else if (anchor == ItemAnchorEnum.WORLD)
            {
                y = 2.2;    // float it over the middle of the table so it is not buried in the felt
            }
            // AVATAR: (0,0,0) — the children are already authored in front of the figure

            return new V3(x + HudOff(seatId, "Dx") / 100.0,
                          y + HudOff(seatId, "Dy") / 100.0,
                          z);
        }

        // Rebuild just the holders after the player retargets one. Cheap: drop the holder items
        // (children go with them) and run BuildHolders again. The client's diff removes the old
        // meshes and re-parents the new ones through applyAnchors().
        private void RebuildHolders()
        {
            var doomed = GameData.Table.Items
                .Where(i => !string.IsNullOrEmpty(i.Anchor))
                .Select(i => i.Id).ToList();
            foreach (var id in doomed) GameData.Table.RemoveItem(id);
            BuildHolders();
        }

        // ---- the controls: items whose click retargets the holder they live in ---------------
        // Each button carries WHICH value it sets as an attribute, and the action reads it off the
        // clicked item — the same pattern every board item in this project already uses.
        /// <summary>
        /// The value a control carries. A PANEL button sends it in args; a board-item click carries
        /// it as an attribute on the clicked item. Both paths are supported so either kind of
        /// control works.
        /// </summary>
        private static string ArgOrItem(ExecuteActionData d, string key)
        {
            if (d?.args != null && d.args.TryGetValue(key, out var fromArgs) && !string.IsNullOrEmpty(fromArgs))
                return fromArgs;
            return d?.Item?.GetStringAttribute(key) ?? "";
        }

        [GameAction] public async Task HudAnchor(ExecuteActionData d)
        {
            var v = ArgOrItem(d, "setAnchor");
            if (!string.IsNullOrEmpty(v)) GameData.Attributes["hudAnchor:" + d.Player!.Id] = v!;
            RebuildHolders();
            await Task.CompletedTask;
        }

        [GameAction] public async Task HudSide(ExecuteActionData d)
        {
            var v = ArgOrItem(d, "setSide");
            if (!string.IsNullOrEmpty(v)) GameData.Attributes["hudSide:" + d.Player!.Id] = v!;
            RebuildHolders();
            await Task.CompletedTask;
        }

        [GameAction] public async Task HudMove(ExecuteActionData d)
        {
            const int STEP = 6;   // hundredths of a world unit per click
            var dir = ArgOrItem(d, "setMove");
            var id = d.Player!.Id;
            int dx = HudOff(id, "Dx"), dy = HudOff(id, "Dy");
            switch (dir)
            {
                case "left":  dx -= STEP; break;
                case "right": dx += STEP; break;
                case "up":    dy += STEP; break;
                case "down":  dy -= STEP; break;
                case "reset": dx = 0; dy = 0; break;
            }
            GameData.Attributes["hudDx:" + id] = dx.ToString();
            GameData.Attributes["hudDy:" + id] = dy.ToString();
            RebuildHolders();
            await Task.CompletedTask;
        }

        /// <summary>
        /// One control in the tray, as its OWN STANDALONE uikit PANEL holding a single button.
        ///
        /// So every button here is a real piece of the project's UI — the same Button node the
        /// games already use, with its own fill keyword, label and hit box — but each one is an
        /// ITEM, placed by the server, in a holder. Nothing arranges the row: the x/y below are the
        /// only thing deciding where each button sits.
        ///
        /// `action` may be null, in which case the panel is a plain text plate (the status readout).
        /// `style` is a UiNode fill keyword: ok | no | primary | team | cur | ghost.
        /// </summary>
        private ItemData Btn(ItemData holder, PlayerData seat, string label, double x, double y,
                             string style, double width, Func<ExecuteActionData, Task>? action,
                             string? argKey = null, string? argValue = null)
        {
            // The value travels in the BUTTON'S ARGS. A panel activation carries args and no clicked
            // item, so reading it off d.Item (the way a board-item click does) silently yields
            // nothing — which is exactly the bug the suite caught when these became panels.
            var args = argKey != null ? new Dictionary<string, string> { { argKey, argValue ?? "" } } : null;

            var content = action != null
                ? UiNode.Button(label, action.Method.Name, args, null, style)
                : UiNode.Text_(label, "8aa0c0", 12);

            var item = addItemTo(holder, Assets.PNL)
                .SetPosition(x, y - 0.30, -1.4)
                .SetOwner(seat.Id)
                .SetUi(width, content);
            // Mirrored onto the item too, so the tray is self-describing (and testable) without
            // digging into the UiNode tree.
            if (argKey != null) item.AddAttribute(argKey, argValue ?? "");
            return item;
        }

        private void BuildHolders()
        {
            foreach (var seat in GameData.Players)
            {
                if (seat.Type == PlayerTypeEnum.EMPTY_SEAT) continue;

                // ---- the TRAY: a holder the player can re-anchor at will ----------------------
                // Anchor and offset come from the seat's own attributes, so clicking a control
                // below changes where this whole tray lives — camera, the seated figure, the world,
                // or a VR hand — with no client change of any kind.
                var anchor = HudAnchorOf(seat.Id);
                var pos = HudHolderPos(seat.Id);
                var hud = addHolder(anchor, seat).SetPosition(pos.X, pos.Y, pos.Z);
                // "tint" is read with parseInt(), so it MUST be 0x-prefixed — a bare "22C55E"
                // parses as 22 (it stops at the C) and the disc comes out near-black.
                // Rotated upright so the flat face looks AT the player: a CYLINDER's unit form
                // lies down (its axis is up), which from the camera reads as a puck seen edge-on.
                // ---- the tray's contents: REAL 3D BUTTONS ------------------------------------
                // Each one is an ordinary item with a printed label. The server gives every button
                // its position, so nothing arranges anything and nothing can reflow. A button is
                // 1 unit tall and as wide as its text, so Scale sets its physical size.
                // Sizes tuned to the client's fixed item-panel pixel size (ITEM_PANEL_PX = 0.0024
                // world units per authored px). A 0.40-wide panel is therefore ~167px of UI — room
                // for a real label at a readable size. Ask for less and you get a thin illegible bar.
                const double BW = 0.40;     // width of one button-panel, in world units (~167px)
                const double ROW = 0.21;    // vertical spacing between rows (a one-button panel is ~0.16 tall)

                // A status readout — a panel with text instead of a button.
                Btn(hud, seat, $"{anchor} · {HudSideOf(seat.Id)} · {HudOff(seat.Id, "Dx")},{HudOff(seat.Id, "Dy")}",
                    0, ROW * 2, "", 0.90, null);

                // Row: WHERE IT HANGS — one button per anchor type.
                var anchors = new (string val, string label, string style)[]
                {
                    (ItemAnchorEnum.CAMERA, "Camera",  "ok"),
                    (ItemAnchorEnum.AVATAR, "Figure",  "team"),
                    (ItemAnchorEnum.WORLD,  "World",   "ghost"),
                    (ItemAnchorEnum.HAND,   "VR hand", "primary"),
                };
                for (int i = 0; i < anchors.Length; i++)
                    Btn(hud, seat, anchors[i].label, -0.66 + i * 0.44, ROW, anchors[i].style, BW,
                        HudAnchor, "setAnchor", anchors[i].val);

                // Row: WHICH SIDE of the view (camera / VR hand only).
                var sides = new[] { "Left", "Right", "Top", "Bottom", "Center" };
                for (int i = 0; i < sides.Length; i++)
                    Btn(hud, seat, sides[i], -0.88 + i * 0.44, 0, sides[i] == "Center" ? "cur" : "primary", BW,
                        HudSide, "setSide", sides[i].ToLowerInvariant());

                // Row: NUDGE it.
                var moves = new (string val, string label)[]
                    { ("left", "◀"), ("right", "▶"), ("up", "▲"), ("down", "▼"), ("reset", "Reset") };
                for (int i = 0; i < moves.Length; i++)
                    Btn(hud, seat, moves[i].label, -0.88 + i * 0.44, -ROW, moves[i].val == "reset" ? "ghost" : "no", BW,
                        HudMove, "setMove", moves[i].val);

                // Row: the original demo actions, to prove a click still reaches a game action.
                Btn(hud, seat, "Play",     -0.44, -ROW * 2, "ok",      BW, PlayMusic);
                Btn(hud, seat, "Stop",      0.00, -ROW * 2, "no",      BW, StopMusic);
                Btn(hud, seat, "End turn",  0.44, -ROW * 2, "primary", BW, EndTurn);

                // ---- a uikit PANEL, in the same holder as the 3D buttons ---------------------
                // A uikit panel is three.js geometry, so it hangs in a holder like anything else:
                // dense UI (a title, wrapped text, a select, real buttons) next to free-form 3D
                // items in one tray. The HOLDER decides where it is and UiWidth how big — uikit
                // only arranges the contents inside that fixed plate, which is why it cannot
                // reflow or resize the way the docked panels do.
                addItemTo(hud, Assets.PNL)
                    .SetPosition(1.45, -0.30, -1.4)      // to the right of the button rows
                    .SetOwner(seat.Id)                    // only this seat's client draws/uses it
                    .SetUi(0.85,                          // 0.85 world units wide (~354px of UI)
                        UiNode.Title("Panel in a holder"),
                        UiNode.Text_("This is a uikit panel — the same UI the games already use — "
                                   + "carried by an ITEM instead of docked to your screen.", "8aa0c0", 12),
                        UiNode.Row(
                            UiNode.Button("Play", nameof(PlayMusic), null, null, "ok"),
                            UiNode.Button("Stop", nameof(StopMusic), null, null, "no")),
                        UiNode.Note("Move the tray with the buttons on the left — the panel goes with it."));

                // ---- a hand, anchored to this seat's FIGURE -----------------------------------
                // Anchored to the avatar, so the WHOLE TABLE sees it — that is what gives a hand
                // presence. The cards carry owner = this seat, so the renderer shows the face to
                // its owner and the back to everyone else.
                var hand = addHolder(ItemAnchorEnum.AVATAR, seat);
                var cards = new[] { Assets.CARD_A, Assets.CARD_B, Assets.CARD_C };
                for (int i = 0; i < cards.Length; i++)
                {
                    // Seat 0 sits at +Z and looks toward the origin, so "in front of the seat" is
                    // NEGATIVE local Z. The first version used +1.1 — behind the seat, right on top
                    // of the camera — which is why the cards filled the screen.
                    addItemTo(hand, cards[i])
                        .SetPosition(-0.34 + i * 0.34, 0.75, -0.55)  // spaced BY THE SERVER, in the seat's space
                        .SetRotation(-55, 0, 0)                      // tilted up toward its owner
                        .SetScale(0.40)
                        .AddAttribute("owner", seat.Id);
                }
            }
        }

        // 2) ENDING A GAME. The demo normally never ends, but the panel's "End game" button sets an
        //    "over" flag. The base checks IsEndGame() after every action; when true it sets
        //    GameStatus=ENDED, fills Winners from GetGameWinners(), runs EndGame(), and the client
        //    pops the game-over overlay showing Attributes["result"].
        protected override Task<bool> IsEndGame() => Task.FromResult(GameData.Attributes.ContainsKey("over"));
        protected override Task EndGame()
        {
            GameData.Attributes["result"] = GameData.Attributes.GetValueOrDefault("result", "Demo ended.");
            return Task.CompletedTask;
        }
        protected override List<PlayerData> GetGameWinners()
        {
            var id = GameData.Attributes.GetValueOrDefault("winnerId", "");
            return GameData.Players.Where(p => p.Id == id).ToList();
        }

        // No AI behaviour — keep the sandbox still. (A real game overrides PlayAI; the default AI
        // would otherwise click random clickable items on an AI seat's turn.)
        public override bool IsAITurn(PlayerData player) => false;

        // ============================================================================
        // 1) ADDING ITEMS TO THE BOARD  (GameData.Table)  — addItem(asset)
        // ============================================================================
        private void BuildBoardItems()
        {
            // A caption. TEXT3D: set the text per item with SetText; colour with "textColor" (bare hex).
            Caption("BOARD ITEMS  (click them!)", 0, 3.2, 0);

            // Every item supports a fluent chain: SetPosition(x,y,z) / SetScale(s | x,y,z) /
            // SetRotation(xDeg,yDeg,zDeg) / AddAttribute(key,val).  X = left/right, Y = up,
            // Z = toward/away from the near seat.  We lay these out left-to-right along X.

            // (a) A procedural DISC (no image file). "tint" colours it ("0xRRGGBB").
            //     INTERACTION: clicking it runs LiftItem (toggles it up/down).
            addItem(Assets.DISC).SetPosition(-4, 0, 0).SetScale(1.4)
                .AddAttribute("tint", "0x2563EB")
                .AddAttribute("demo", "1")
                .AddAction(LiftItem);                 // clickable by ANYONE (ClickActions[""])
            Caption("disc · click = lift", -4, 1.2, 0, 0.28);

            // (b) A 3D MODEL from a file. INTERACTION: clicking spins it (SpinItem).
            addItem(Assets.MODEL).SetPosition(-1.3, 0, 0).SetScale(1)
                .AddAttribute("demo", "1")
                .AddAction(SpinItem);
            Caption("model · click = spin", -1.3, 1.2, 0, 0.28);

            // (c) An image CARD (TOKEN). INTERACTION: clicking plays a sound (Beep).
            addItem(Assets.CARD).SetPosition(1.3, 0, 0).SetScale(1.6)
                .AddAttribute("demo", "1")
                .AddAction(Beep);
            Caption("card · click = beep", 1.3, 1.2, 0, 0.28);

            // (d) An item only ONE seat can see & click. Visible[seatId]=true hides it from
            //     everyone else; giving ClickActions only that seat makes it their button.
            var seatA = getPlayerByAttribute("type", "a");
            if (seatA != null)
            {
                var it = addItem(Assets.DISC).SetPosition(4, 0, 0).SetScale(1.4)
                    .AddAttribute("tint", "0x22C55E").AddAttribute("demo", "1");
                it.AddAction(seatA.Id, SpinItem);     // only seat A's user can click it
                it.Visible[seatA.Id] = true;          // and only seat A even sees it
                Caption("private to seat A", 4, 1.2, 0, 0.28);
            }

            // (e) MOVING an item across the board: each click steps it right (and wraps).
            addItem(Assets.DISC).SetPosition(-4, 0, -2.4).SetScale(1.2)
                .AddAttribute("tint", "0x9333EA").AddAttribute("demo", "1")
                .AddAction(MoveItem);
            Caption("disc · click = walk right", 0, 3.2 - 3.5, -2.4, 0.28);
        }

        // ============================================================================
        // 2) ADDING ITEMS TO A PLAYER'S HAND  (player.Hand)  and  TABLE  (player.Table)
        //    Hands/tables render anchored near that seat. Do it for BOTH seats so whoever
        //    joins sees their own.
        // ============================================================================
        private void BuildPlayerZones()
        {
            foreach (var seat in GameData.Players)
            {
                // --- the player's HAND: addItemToPlayerHand(seat, asset) ---
                // A private card whose FACE only its owner sees: set the "owner" attribute and the
                // client draws the back to everyone else. (The data is still broadcast — this hides
                // it in the UI, which is the platform's pragmatic privacy; see the notes on secrecy.)
                addItemToPlayerHand(seat, Assets.CARD).SetPosition(-0.8, 0, 0).SetScale(1.4)
                    .AddAttribute("owner", seat.Id);
                addItemToPlayerHand(seat, Assets.CARD).SetPosition(0.8, 0, 0).SetScale(1.4)
                    .AddAttribute("owner", seat.Id);

                // --- the player's personal TABLE: addItemToPlayerTable(seat, asset) ---
                // A disc parked in front of that seat, clickable by anyone (e.g. a shared token).
                addItemToPlayerTable(seat, Assets.DISC).SetPosition(0, 0, 0).SetScale(1.0)
                    .AddAttribute("tint", "0xF59E0B")
                    .AddAction(SpinItem);
            }
        }

        // Little helper: a floating 3D caption. Shows SetText + the "textColor" (bare hex) attribute.
        private ItemData Caption(string text, double x, double y, double z, double scale = 0.4)
            => addTextItem(Assets.TEXT).SetText(text).SetPosition(x, y, z).SetScale(scale)
                   .AddAttribute("textColor", "e8edf5");

        // ============================================================================
        // 6) THE REMAINING ASSET TYPES — a DIE, an ARROW, a TEXTBLOCK, a rigged MODEL, and
        //    LOOPING music (played from the panel). Laid out in a back row (z = -4).
        // ============================================================================
        private void BuildAssetGallery()
        {
            Caption("ASSET GALLERY", 0, 3.2, -4, 0.4);

            // A procedural DIE. "sides" sets the range; "result" is the shown face ("0" = "?").
            // INTERACTION: click to roll (RollDie sets a new result).
            addItem(Assets.DIE).SetPosition(-4, 0.5, -4).SetScale(1)
                .AddAttribute("sides", "6").AddAttribute("result", "0")
                .AddAttribute("demo", "1").AddAction(RollDie);
            Caption("die · click = roll", -4, 1.6, -4, 0.26);

            // A procedural ARROW. "len" = length; rotation.y aims it; "tint" colours it.
            // INTERACTION: click to spin it around (re-aim).
            addItem(Assets.ARROW).SetPosition(-1.3, 0.1, -4).SetRotation(0, 0, 0)
                .AddAttribute("len", "2").AddAttribute("tint", "0x22C55E")
                .AddAttribute("demo", "1").AddAction(SpinItem);
            Caption("arrow · click = aim", -1.3, 1.6, -4, 0.26);

            // A TEXTBLOCK — a billboard panel of text that always faces the camera.
            addItem(Assets.BLOCK).SetText("Hello!\nI'm a text block").SetPosition(1.5, 1.2, -4).SetScale(1)
                .AddAttribute("demo", "1");
            Caption("text block (billboard)", 1.5, 2.2, -4, 0.26);

            // A RIGGED model with animation clips. AnimationIdx picks the clip (-1 = none).
            // INTERACTION: click to cycle to the next clip (CycleAnim).
            addItem(Assets.HERO).SetPosition(4, 0, -4).SetScale(2)
                .AddAttribute("demo", "1").AddAction(CycleAnim);
            Caption("model · click = next animation", 4, 2.4, -4, 0.26);
        }

        // ============================================================================
        // 5) BUILT-IN SELECT-THEN-MOVE. FreeMoveGameFlow (which this game inherits INSTEAD of
        //    BaseGameFlow — that is the opt-in) provides makeMovable() (click to select, highlights
        //    in place) and makeMoveSurface() (click the surface to move the selected piece to the
        //    click point). D&D opts in the same way. A game that inherits BaseGameFlow directly
        //    does NOT expose these actions at all, which is the point: MoveHere moves a piece with
        //    no rules attached, and every game used to inherit it whether it wanted it or not.
        // ============================================================================
        private void BuildMoveDemo()
        {
            Caption("SELECT A PIECE, THEN CLICK THE MAT", -3.5, 3.0, 4, 0.3);

            // The mat: a wide flat disc that acts as the movement surface.
            var mat = addItem(Assets.DISC).SetPosition(-3.5, -0.05, 4).SetScale(5, 0.2, 3)
                .AddAttribute("tint", "0x334155").AddAttribute("demo", "1");
            makeMoveSurface(mat);

            // The movable piece sitting on the mat.
            var piece = addItem(Assets.MODEL).SetPosition(-4.5, 0.2, 4).SetScale(1)
                .AddAttribute("demo", "1");
            makeMovable(piece);
        }

        // ============================================================================
        // 4) ITEM-ONTO-ITEM ("drag"). NOTE: the client has no pointer-drag gesture, so the
        //    platform pattern for "drop A onto B" is: click the SOURCE (DragStart remembers it),
        //    then click the TARGET (DragOnto acts on both). ExecuteActionData also carries a
        //    dragTargetItemId field reserved for a future true drag.
        // ============================================================================
        private void BuildDragDemo()
        {
            Caption("CLICK A GREEN DISC, THEN A RED ONE", 3.5, 3.0, 4, 0.3);

            // Two "source" discs (green) and one "target" disc (red). Click a source, then the
            // target, and the source jumps onto the target.
            addItem(Assets.DISC).SetPosition(2.5, 0, 4).SetScale(1)
                .AddAttribute("tint", "0x22C55E").AddAttribute("demo", "1").AddAction(DragStart);
            addItem(Assets.DISC).SetPosition(3.5, 0, 4).SetScale(1)
                .AddAttribute("tint", "0x22C55E").AddAttribute("demo", "1").AddAction(DragStart);
            addItem(Assets.DISC).SetPosition(4.8, 0, 4.6).SetScale(1.3)
                .AddAttribute("tint", "0xE03131").AddAttribute("demo", "1").AddAction(DragOnto);
        }

        // ============================================================================
        // 1) TURN SYSTEM. CurrentTurnId tracks whose turn it is; advanceNextTurn() rotates it
        //    through the seats. Here we show the current player's name and a token that ONLY the
        //    current seat can click; clicking it (or the panel's "End turn") passes the turn.
        //    We rebuild just this small area each time (tagged "turnarea") rather than the whole scene.
        // ============================================================================
        private void RefreshTurnArea()
        {
            foreach (var it in getItemsByAttribute("turnarea")) removeItem(it.Id);

            var current = GameData.Players.FirstOrDefault(p => p.Id == GameData.CurrentTurnId);
            string who = current != null ? PlayerDisplayName(current) : "?";
            addTextItem(Assets.TEXT).SetText("TURN: " + who).SetPosition(0, 5, 0).SetScale(0.6)
                .AddAttribute("textColor", "ffd166").AddAttribute("turnarea", "1");

            // A token clickable ONLY by whoever controls the current seat (hotseat-friendly).
            var token = addItem(Assets.DISC).SetPosition(0, 0.2, 2).SetScale(1.2)
                .AddAttribute("tint", "0xF59E0B").AddAttribute("turnarea", "1");
            if (current != null)
            {
                var controllingSeatIds = GameData.Players
                    .Where(p => current.User != null && p.User?.Id == current.User.Id)
                    .Select(p => p.Id).ToList();
                if (controllingSeatIds.Count == 0) controllingSeatIds.Add(current.Id);  // AI/empty seat
                foreach (var sid in controllingSeatIds) token.AddAction(sid, EndTurn);
            }
            Caption("your turn · click = end turn", 0, 1.4, 2, 0.26).AddAttribute("turnarea", "1");
        }

        // ============================================================================
        // 3) INTERACTIONS.  A [GameAction] is a public async Task M(ExecuteActionData data).
        //    Only [GameAction]-marked methods can be invoked by clients (security allow-list).
        //    `data.Item`   = the clicked item (null for panel-only actions)
        //    `data.Player` = the acting seat
        //    Mutate GameData / items here; the base broadcasts the result automatically.
        // ============================================================================

        // Clicking a model spins it a bit (and pulses its scale). Reads/writes the clicked item.
        // 3) UNDO: SaveUndoPoint() snapshots the state BEFORE the change, so the Undo button (shown
        //    to whoever made the last move) can roll it back. Add it to any real, reversible action.
        [GameAction]
        public async Task SpinItem(ExecuteActionData data)
        {
            if (data.Item == null) return;
            SaveUndoPoint();
            data.Item.Rotation.Y += 30;                       // rotate 30° each click
            data.Item.Scale.X = data.Item.Scale.X > 2 ? 1 : data.Item.Scale.X + 0.3;  // pulse width
            await Task.CompletedTask;
        }

        // Clicking a disc toggles it up/down. Stores the up/down flag as an attribute on the item.
        [GameAction]
        public async Task LiftItem(ExecuteActionData data)
        {
            if (data.Item == null) return;
            SaveUndoPoint();
            bool up = data.Item.GetStringAttribute("up") == "1";
            data.Item.Position.Y = up ? 0 : 1.5;
            data.Item.Attributes["up"] = up ? "0" : "1";      // overwrite (never AddAttribute an existing key)
            await Task.CompletedTask;
        }

        // Clicking a disc walks it one step to the right, wrapping around. Shows moving an item
        // by changing its Position (the client tweens/renders the new position on the next update).
        [GameAction]
        public async Task MoveItem(ExecuteActionData data)
        {
            if (data.Item == null) return;
            SaveUndoPoint();
            double x = data.Item.Position.X + 2;
            if (x > 4) x = -4;                                 // wrap back to the left
            data.Item.Position.X = x;
            await Task.CompletedTask;
        }

        // 6) Roll the clicked die: set a new "result" (1..sides). result "0" renders as "?".
        [GameAction]
        public async Task RollDie(ExecuteActionData data)
        {
            if (data.Item == null) return;
            SaveUndoPoint();
            int sides = data.Item.GetIntAttribute("sides"); if (sides < 2) sides = 6;
            data.Item.Attributes["result"] = new Random().Next(1, sides + 1).ToString();
            data.Item.Rotation.Y += 90;                        // visible feedback on every roll
            await Task.CompletedTask;
        }

        // 6) Cycle a rigged model to its next animation clip. The client plays AnimationIdx; we
        //    don't know the clip count here, so we cycle 0..5 then back to none (-1). Out-of-range
        //    indices simply play nothing until they wrap to a valid clip.
        [GameAction]
        public async Task CycleAnim(ExecuteActionData data)
        {
            if (data.Item == null) return;
            SaveUndoPoint();
            data.Item.AnimationIdx = data.Item.AnimationIdx >= 5 ? -1 : data.Item.AnimationIdx + 1;
            await Task.CompletedTask;
        }

        // 4) "Drag" step 1: remember which item was picked (store its id in an attribute).
        [GameAction]
        public async Task DragStart(ExecuteActionData data)
        {
            if (data.Item == null) return;
            GameData.Attributes["dragSrc"] = data.itemId;      // remember the source item
            await Task.CompletedTask;
        }

        // 4) "Drag" step 2: drop the remembered source onto this target (snap it on top of it).
        [GameAction]
        public async Task DragOnto(ExecuteActionData data)
        {
            if (data.Item == null) return;
            var srcId = GameData.Attributes.GetValueOrDefault("dragSrc", "");
            var src = GameData.FindItem(srcId);
            if (src == null) return;
            SaveUndoPoint();
            src.Position.X = data.Item.Position.X;             // land on the target
            src.Position.Y = data.Item.Position.Y + 0.3;
            src.Position.Z = data.Item.Position.Z;
            GameData.Attributes.Remove("dragSrc");
            await Task.CompletedTask;
        }

        // 1) Pass the turn to the next seat, then refresh the turn indicator + per-turn token.
        [GameAction]
        public async Task EndTurn(ExecuteActionData data)
        {
            SaveUndoPoint();
            advanceNextTurn();
            RefreshTurnArea();
            await Task.CompletedTask;
        }

        // Clicking a card plays a sound. We drop any previous sound item first so it can replay.
        [GameAction]
        public async Task Beep(ExecuteActionData data)
        {
            getItemsByAsset(Assets.BEEP).ForEach(s => removeItem(s.Id));
            playSound(Assets.BEEP, "ONCE");                    // "ONCE" or "LOOP"
            await Task.CompletedTask;
        }

        // ============================================================================
        // 4) CONTROL-PANEL actions.  These come from the HTML demo console (client-side,
        //    game-play.component.ts -> setupDemoConsole()).  The panel calls
        //    executeActionArgs(gameId, seatId, "PanelSpawn", { color: "..." }); the value
        //    arrives here via Arg(data,"color").  No clicked 3D item is involved.
        // ============================================================================

        // Spawn a new clickable disc at a random spot on the board, in the chosen colour.
        [GameAction]
        public async Task PanelSpawn(ExecuteActionData data)
        {
            var rnd = new Random();
            string color = Arg(data, "color");
            if (string.IsNullOrEmpty(color)) color = TINTS[rnd.Next(TINTS.Length)];
            double x = Math.Round((rnd.NextDouble() * 8 - 4), 2);
            double z = Math.Round((rnd.NextDouble() * 3 - 1.5), 2);
            addItem(Assets.DISC).SetPosition(x, 0, z).SetScale(1.2)
                .AddAttribute("tint", color)
                .AddAttribute("demo", "1")
                .AddAttribute("spawned", "1")
                .AddAction(LiftItem);
            await Task.CompletedTask;
        }

        // Remove everything the panel spawned.
        [GameAction]
        public async Task PanelClear(ExecuteActionData data)
        {
            getItemsByAttribute("spawned").ForEach(it => removeItem(it.Id));
            await Task.CompletedTask;
        }

        // 6) Start looping music (a SOUND item with PlayType "LOOP"). Drop any prior copy first.
        [GameAction]
        public async Task PlayMusic(ExecuteActionData data)
        {
            getItemsByAsset(Assets.MUSIC).ForEach(s => removeItem(s.Id));
            playSound(Assets.MUSIC, "LOOP");
            await Task.CompletedTask;
        }

        // 6) Stop the looping music by removing the sound item.
        [GameAction]
        public async Task StopMusic(ExecuteActionData data)
        {
            getItemsByAsset(Assets.MUSIC).ForEach(s => removeItem(s.Id));
            await Task.CompletedTask;
        }

        // 2) End the demo "game": flag it over and record who clicked as the winner. The base's
        //    end-of-action check then ends the game and the client shows the game-over overlay.
        [GameAction]
        public async Task EndDemo(ExecuteActionData data)
        {
            GameData.Attributes["over"] = "1";
            GameData.Attributes["winnerId"] = data.Player?.Id ?? "";
            GameData.Attributes["result"] = (data.Player != null ? PlayerDisplayName(data.Player) : "Someone")
                                            + " ended the demo.";
            await Task.CompletedTask;
        }
    }
}
