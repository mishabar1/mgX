import {Component, OnDestroy, OnInit, ChangeDetectionStrategy, NgZone} from '@angular/core';
import {SignalrService} from '../../services/SignalrService';
import {DALService, GameType} from '../../dal/dal.service';
import {GameData} from '../../entities/game.data';
import {PlayerData} from '../../entities/player.data';
import {RouteNames} from '../../app-routing.module';
import {Router} from '@angular/router';
import {UserData} from '../../entities/user.data';
import {GeneralService} from '../../bl/general.service';
import {ConfirmationService} from 'primeng/api';
import {GAMES_BASE} from '../../bl/mg.three';
import {Subscription, firstValueFrom} from 'rxjs';
import {I18nService, LANGS, Lang} from '../../bl/i18n.service';
import {botLook} from '../../bl/look';
import {TurnAlertService} from '../../bl/turn-alert.service';
import {TvService} from '../../bl/tv.service';

// =====================================================================================
// THE GAMES LIST. Every game on the server, in four groups: mine (I sit there or made it),
// the open tables of others (waiting for players), what others are playing now, and the finished
// ones (folded). Each card says in words where the game stands, shows who sits there, and offers
// one thing to do. Below: the new-game shelf; a cover opens a sheet that says what the game is
// before the table is made.
// =====================================================================================
@Component({
    selector: 'app-games-list',
    templateUrl: './games-list.component.html',
    styleUrls: ['./games-list.component.scss'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class GamesListComponent implements OnInit, OnDestroy {

  games: GameData[] = [];
  sections: {key: string, title: string, games: GameData[]}[] = [];
  done: GameData[] = [];
  showDone = false;
  private reconnectSub?: Subscription;
  gameTypes: GameType[] = [];   // creatable games, from the server
  picked?: GameType;            // the new game whose sheet is open
  assetsBase = GAMES_BASE;      // cover images are hosted by the server
  user!: UserData;
  langs = LANGS;
  botLook = botLook;

  constructor(public signalRService: SignalrService,
              public i18n: I18nService,
              private router: Router,
              private generalService: GeneralService,
              private zone: NgZone,
              private confirmationService: ConfirmationService,
              public alerts: TurnAlertService,
              private tv: TvService,
              private dalService: DALService) {
  }

  ngOnInit(): void {
    if (this.tv.on) { this.tv.idle(); return; }   // a TV has no games list: it waits on its own screen
    this.user = this.generalService.User!;
    this.updateGamesList();
    this.dalService.getGameTypes().subscribe(list => { this.gameTypes = list; });

    // Only the list pings reach this view (NotificationHub / SignalrService).
    this.signalRService.watchLobby();
    // SignalR calls back outside Angular's zone: refresh inside it, or the screen would not repaint.
    this.signalRService.hubConnection?.on('GamesUpdated', () => this.zone.run(() => this.updateGamesList()));
    this.signalRService.hubConnection?.on('GameDeleted', () => this.zone.run(() => this.updateGamesList()));
    // Games made, started or deleted while the socket was down: fetch the list again.
    this.reconnectSub = this.signalRService.reconnected$.subscribe(() => this.zone.run(() => this.updateGamesList()));
  }

  ngOnDestroy(): void {
    this.reconnectSub?.unsubscribe();
    // off(name) clears every handler of that name: none of this view's may outlive it.
    this.signalRService.hubConnection?.off('GamesUpdated');
    this.signalRService.hubConnection?.off('GameDeleted');
    this.signalRService.unwatchLobby();
  }

  /** Sign out: drop the token and the user, close the socket, back to the login. */
  logout() {
    this.signalRService.stopConnection();
    this.generalService.clearAuth();
    this.tv.set(false);   // a TV stops being one when it signs out
    this.router.navigate([RouteNames.Home]);
  }

  // The language of this user, for the whole app. The list is fetched again because the server
  // writes the result lines of finished 2D games in it.
  setLang(lang: Lang) {
    this.i18n.set(lang, () => this.updateGamesList());
  }

  updateGamesList() {
    this.dalService.getGamesList().subscribe((list: GameData[]) => {
      this.games = list;
      const status = (g: GameData) => String(g.gameStatus);
      const waiting = (g: GameData) => status(g) === 'CREATED' || status(g) === 'SETUP';
      const mine = list.filter(g => status(g) !== 'ENDED' && (g.creatorId === this.user.id || this.sits(g)));
      const others = list.filter(g => !mine.includes(g));
      this.sections = [
        {key: 'mine', title: 'lb.yours', games: mine},
        {key: 'open', title: 'lb.openTables', games: others.filter(waiting)},
        {key: 'live', title: 'lb.live', games: others.filter(g => status(g) === 'PLAY')},
      ];
      this.done = list.filter(g => status(g) === 'ENDED');
    });
  }

  private sits(g: GameData): boolean { return (g.players || []).some(p => p.user?.id === this.user.id); }

  // ---- a card ----
  cover(g: GameData): string {
    const t = this.gameTypes.find(x => x.type === g.gameType);
    return t ? GAMES_BASE + t.image : '';
  }
  seated(g: GameData): PlayerData[] { return (g.players || []).filter(p => p.type !== 'EMPTY_SEAT'); }
  /** The seats still needed to start: empty places drawn after the people. */
  freeSeats(g: GameData): number[] {
    const s = String(g.gameStatus);
    if (s !== 'CREATED' && s !== 'SETUP') return [];
    return Array(Math.max(0, (g.minPlayers || 0) - this.seated(g).length)).fill(0);
  }
  seatName(p: PlayerData): string { return p.user?.name || p.name || this.i18n.t('list.ai'); }
  initials(name?: string): string {
    const w = (name || '?').trim().split(/[\s_]+/).filter(x => x);
    return (w.length > 1 ? w[0][0] + w[1][0] : (w[0] || '?').slice(0, 2)).toUpperCase();
  }
  hue(i: number, g: GameData): string { return String((i * 360 / Math.max(1, this.seated(g).length)) + 24); }

  stateClass(g: GameData): string {
    const s = String(g.gameStatus);
    if (s === 'PLAY') return 'play';
    if (s === 'ENDED') return 'ended';
    return this.seated(g).length >= (g.minPlayers || 0) ? 'ready' : 'wait';
  }
  stateText(g: GameData): string {
    const s = String(g.gameStatus), n = this.seated(g).length;
    if (s === 'PLAY') return this.i18n.t('lb.playing');
    if (s === 'ENDED') return g.attributes?.result || this.i18n.t('list.finished');
    return n >= (g.minPlayers || 0) ? this.i18n.t('lb.ready', [n]) : this.i18n.t('lb.waiting', [n, g.minPlayers || 0]);
  }
  private mine(g: GameData): boolean { return g.creatorId === this.user.id || this.sits(g); }
  private hasFreeSeat(g: GameData): boolean { return (g.players || []).some(p => p.type === 'EMPTY_SEAT'); }
  /** The one thing to do with this game, as a text key. */
  goText(g: GameData): string {
    const s = String(g.gameStatus);
    if (s === 'ENDED') return 'lb.goResult';
    if (s === 'PLAY') return this.mine(g) ? 'lb.goContinue' : 'lb.goWatch';
    return this.mine(g) || !this.hasFreeSeat(g) ? 'lb.goOpen' : 'lb.goJoin';
  }
  /** Bright for my own tables and for a free seat; plain for watching and for results. */
  goPrimary(g: GameData): boolean {
    const s = String(g.gameStatus);
    return s !== 'ENDED' && (this.mine(g) || (s !== 'PLAY' && this.hasFreeSeat(g)));
  }
  about(t: GameType): string { return t.about?.[this.i18n.lang === 'ru' ? 1 : this.i18n.lang === 'he' ? 2 : 0] || ''; }

  // A 2D game has one view for everything, the waiting room included; a 3D game has its waiting
  // room and its scene.
  private view(game: GameData, started: boolean): string {
    return game.mode === '2D' ? RouteNames.Game2d : started ? RouteNames.GamePlay : RouteNames.GameSetup;
  }

  createGame(gameType: string) {
    this.picked = undefined;
    this.dalService.createGame(this.user.id, gameType).subscribe(game => {
      this.router.navigate([this.view(game, false), game.id]);
    });
  }

  // Learn by playing: a table of your own with bots in the seats it needs, started at once; the game's
  // "what now" line then says at every step what to do.
  async practice(gameType: string) {
    this.picked = undefined;
    const me = this.user, game = await firstValueFrom(this.dalService.createGame(me.id, gameType));
    const seats = game.players || [];
    if (!seats.some(p => p.user?.id === me.id)) {
      const free = seats.find(p => String(p.type) === 'EMPTY_SEAT');
      if (free) { await firstValueFrom(this.dalService.joinGame(game.id, free.id, me, 'HUMAN')); free.type = 'HUMAN' as any; }
    }
    const empty = seats.filter(p => String(p.type) === 'EMPTY_SEAT');
    const bots = Math.max(0, (game.minPlayers || 2) - (seats.length - empty.length));
    for (const seat of empty.slice(0, bots)) await firstValueFrom(this.dalService.joinGame(game.id, seat.id, null, 'AI'));
    await firstValueFrom(this.dalService.startGame(game.id));
    this.router.navigate([this.view(game, true), game.id]);
  }

  // A game that runs or has finished opens on its table; one that waits, on its waiting room.
  openGame(game: GameData) {
    const s = String(game.gameStatus);
    this.router.navigate([this.view(game, s === 'PLAY' || s === 'ENDED'), game.id]);
  }

  // Housekeeping: clear the whole list. It names the count, because "delete all" with no number
  // is exactly the prompt people click through.
  deleteAll() {
    const n = this.games.length;
    if (!n) return;
    this.confirmationService.confirm({
      header: this.i18n.t('list.delAllTitle'),
      message: this.i18n.t('list.delAllMsg', [n]),
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: this.i18n.t('list.delAllOk', [n]),
      rejectLabel: this.i18n.t('cancel'),
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-outlined',
      // the server sends a GameDeleted per game, which refreshes the list; this is for a dropped socket
      accept: () => this.dalService.deleteAllGames().subscribe({
        next: () => this.updateGamesList(),
        error: () => this.updateGamesList(),
      }),
    });
  }

  delete(game: GameData) {
    this.confirmationService.confirm({
      header: this.i18n.t('list.delTitle'),
      message: this.i18n.t('list.delMsg', [game.name]),
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: this.i18n.t('list.delete'),
      rejectLabel: this.i18n.t('cancel'),
      acceptButtonStyleClass: 'p-button-danger',
      rejectButtonStyleClass: 'p-button-secondary p-button-outlined',
      accept: () => this.dalService.deleteGame(game.id).subscribe()
    });
  }
}
