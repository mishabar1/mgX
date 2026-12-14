import {AfterViewInit, ChangeDetectionStrategy, Component, ElementRef, NgZone, OnDestroy, OnInit, ViewChild, ViewEncapsulation} from '@angular/core';
import {ActivatedRoute, Router} from '@angular/router';
import {SignalrService} from '../../services/SignalrService';
import {UnsubscriberService} from '../../services/unsubscriber.service';
import {DALService} from '../../dal/dal.service';
import {GeneralService} from '../../bl/general.service';
import {VoiceService} from '../../bl/voice.service';
import {GameData} from '../../entities/game.data';
import {RouteNames} from '../../app-routing.module';
import {MgStage} from '../../bl/mg.stage';
import {TurnAlertService} from '../../bl/turn-alert.service';
import {TvService} from '../../bl/tv.service';

// =====================================================================================
// THE STAGE VIEW. A 3D game drawn as HTML in 3D space (bl/mg.stage.ts) instead of with three.js:
// for a phone or a computer screen. The server names the games it can draw (GameData.stage), and
// such a game opens here; the three.js view (game-play) stays one button away, for VR.
// Around the scene (on the UI kit) this view has what the 3D view has: the way back, undo, the "what now"
// line the server wrote, the voice controls and the end of the game; and two things of its own:
// where the camera stands (at the seat, or above the table), and "confirm moves": a tap marks the move,
// a second tap or Confirm makes it (on by default on a touch screen, where a finger can miss).
// =====================================================================================
@Component({
    selector: 'app-game-stage',
    templateUrl: './game-stage.component.html',
    styleUrls: ['./game-stage.component.scss'],
    providers: [UnsubscriberService],
    changeDetection: ChangeDetectionStrategy.Eager,
    encapsulation: ViewEncapsulation.None,   // the stage makes its own elements, which the styles have to reach
    host: {dir: 'ltr'},                      // a 3D game is English only, whatever the user's language
    standalone: false
})
export class GameStageComponent implements OnInit, AfterViewInit, OnDestroy {

  @ViewChild('scene', {static: true}) scene!: ElementRef<HTMLElement>;
  @ViewChild('hand', {static: true}) hand!: ElementRef<HTMLElement>;   // what this seat holds (a hand of cards)

  gameId = '';
  /** The sheet that shows this table on a TV is open. */
  tvs = false;
  game?: GameData;
  stage?: MgStage;
  now = '';             // "what now" for this seat (or for a watcher): the server's line
  score = '';           // the game's score, if it keeps one (attribute "score")
  panel: any[] | null = null;   // this seat's panel (PlayerData.screen), drawn by comps/stage-panel
  pictures: {[model: string]: {pic: string}} = {};
  room = {left: 0, right: 0, bottom: 0};   // what the panels take of the screen: the scene keeps clear of it
  myTurn = false;       // this seat has to act now (the server's "act:<seat>")
  endMessage = '';
  view: 'seat' | 'above' = 'seat';
  settings = false;     // the settings sheet is open
  pending = false;      // a move waits for its confirmation
  buttons: {id: string, label: string}[] = [];   // this seat's buttons in the scene (clickable items with a "label"), also shown at the bottom
  confirmMoves = GameStageComponent.confirmSetting();
  private lastStatus = '';

  constructor(private signalR: SignalrService,
              private router: Router,
              private zone: NgZone,
              private route: ActivatedRoute,
              private unsubscriber: UnsubscriberService,
              private general: GeneralService,
              private voice: VoiceService,
              public alerts: TurnAlertService,
              public tv: TvService,
              private dal: DALService) {
  }

  ngOnInit() {
    this.gameId = this.route.snapshot.paramMap.get('id') || '';
    this.signalR.watchGame(this.gameId);

    this.signalR.hubConnection?.off('GameUpdated');
    this.signalR.hubConnection?.on('GameUpdated', data => {
      if (String(data?.id) !== this.gameId) return;
      this.zone.run(() => this.show(data));   // SignalR calls back outside Angular's zone
    });
    this.signalR.hubConnection?.off('GameDeleted');
    this.signalR.hubConnection?.on('GameDeleted', id => {
      if (String(id) === this.gameId) this.zone.run(() => this.router.navigate([RouteNames.GamesList]));
    });
    // Updates sent while the socket was down are gone: fetch the state again.
    this.unsubscriber.takeUntilDestroy(this.signalR.reconnected$).subscribe(() => this.fetch());
  }

  ngAfterViewInit() {
    this.fetch();
  }

  ngOnDestroy() {
    this.signalR.hubConnection?.off('GameUpdated');
    this.signalR.hubConnection?.off('GameDeleted');
    this.signalR.unwatchGame(this.gameId);
    this.voice.leave();
    this.stage?.dispose();
  }

  private fetch() {
    this.dal.getGameById(this.gameId).subscribe(game => {
      if (!game) { this.router.navigate([RouteNames.GamesList]); return; }
      this.show(game);
    });
  }

  private show(game: GameData) {
    this.game = game;
    this.alerts.seen(game);
    if (!this.stage) {
      this.stage = new MgStage(this.scene.nativeElement, this.hand.nativeElement);
      this.stage.onAction = (itemId, action, at) => this.signalR.executeAction(this.gameId, this.mySeat, itemId, action, '', at);
      this.stage.onPending = pending => this.pending = pending;
      this.stage.onButtons = buttons => this.buttons = buttons;
      this.stage.confirmMoves = this.confirmMoves;
      this.stage.load(game, this.mySeat);
    } else {
      this.stage.update(game, this.mySeat);
    }
    this.now = String(game.attributes?.['now:' + this.mySeat] || game.attributes?.['now'] || '');
    this.score = String(game.attributes?.['score'] || '');
    this.panel = game.players?.find(p => p.id === this.mySeat)?.screen || null;
    if (this.panel?.length && !Object.keys(this.pictures).length) MgStage.pictureList().then(p => this.pictures = p);
    if (!this.panel?.length || this.tv.on) this.room = {left: 0, right: 0, bottom: 0};
    const seat = game.players?.find(p => p.id === this.mySeat);
    // this seat's move: its colour is the one to move, or (a game without a "turn") the line asks it to act
    this.myTurn = !!seat && game.attributes?.['act:' + seat.id] === '1';
    // The end is announced when the game first ends, and taken back if it goes on (an undo).
    const status = String(game.gameStatus);
    if (status === 'ENDED' && this.lastStatus !== 'ENDED') this.endMessage = game.attributes?.['result'] || 'Game over';
    else if (status !== 'ENDED') this.endMessage = '';
    this.lastStatus = status;
  }

  /** The seat this user holds in the game, if any. */
  get mySeat(): string {
    const me = this.general.User?.id;
    return this.game?.players?.find(p => !!me && p.user?.id === me)?.id || '';
  }

  // Only the game's creator may start it again.
  get isCreator(): boolean {
    const me = this.general.User?.id;
    return !!me && this.game?.creatorId === me;
  }

  // Undo is for the player who made the last move, and only for that move.
  /** A press on the seat's panel: its action, sent as this seat. */
  panelAct(e: {action: string, args: {[k: string]: string}}) {
    if (this.mySeat) this.signalR.executeActionArgs(this.gameId, this.mySeat, e.action, e.args);
  }

  get canUndo(): boolean {
    const last = this.game?.attributes?.['lastHumanActor'];
    return !!this.mySeat && !!last && this.mySeat === last;
  }

  /** "Confirm moves", remembered on this device: on by default where the screen is touched. */
  private static confirmSetting(): boolean {
    try {
      const saved = localStorage.getItem('mgx.confirmMoves');
      return saved === null ? matchMedia('(pointer: coarse)').matches : saved === '1';
    } catch { return false; }
  }

  setConfirm(on: boolean) {
    this.confirmMoves = on;
    try { localStorage.setItem('mgx.confirmMoves', on ? '1' : '0'); } catch { /* not kept: still on for now */ }
    if (this.stage) this.stage.confirmMoves = on;
    if (!on) this.stage?.cancelPending();
  }

  confirm() { this.stage?.confirmPending(); }
  cancel() { this.stage?.cancelPending(); }

  /** Look from the seat or from above; the one already chosen goes back to its place. */
  look(view: 'seat' | 'above') {
    this.view = view;
    this.stage?.look(view);
  }

  back() {
    this.router.navigate([RouteNames.GamesList]);
  }

  undo() {
    this.dal.undoGame(this.gameId).subscribe();
  }

  /** The same game in the three.js view, which also opens in VR. */
  open3d() {
    this.router.navigate([RouteNames.GamePlay, this.gameId], {queryParams: {view: '3d'}});
  }

  // The same game from the start (Setup + Start); the fresh table arrives as an update.
  playAgain() {
    this.endMessage = '';
    this.lastStatus = '';
    this.dal.setupGame(this.gameId, this.general.User!.id).subscribe(() => this.dal.startGame(this.gameId).subscribe());
  }
}
