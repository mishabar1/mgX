import {ChangeDetectionStrategy, Component, NgZone, OnDestroy, OnInit, ViewEncapsulation} from '@angular/core';
import {ActivatedRoute, Router} from '@angular/router';
import {SignalrService} from '../../services/SignalrService';
import {UnsubscriberService} from '../../services/unsubscriber.service';
import {DALService} from '../../dal/dal.service';
import {GeneralService} from '../../bl/general.service';
import {I18nService} from '../../bl/i18n.service';
import {VoiceService} from '../../bl/voice.service';
import {TurnAlertService} from '../../bl/turn-alert.service';
import {GameData} from '../../entities/game.data';
import {RouteNames} from '../../app-routing.module';
import {GAMES_BASE} from '../../bl/mg.three';
import type {UiNode} from '../../bl/mg.panel3d';

// =====================================================================================
// THE 2D CLIENT. A 2D game (GameData.mode === '2D') has no scene: the server sends this viewer's
// whole screen as a tree of UiNode (GameData.screen), already in their language, and this view
// turns every node into one HTML element. It knows no game: not the texts, not the buttons, not
// the layout. The look is the game's own stylesheet (GameData.css, served with the game's other
// assets); a game without one gets the plain look in game-2d.component.scss.
//
// One node -> one element with the classes "t-<type>", "s-<keyword>" for each Style keyword, and
// the node's own Class. Entities/UiNode.cs lists what a node may carry.
// =====================================================================================
@Component({
    selector: 'app-game-2d',
    templateUrl: './game-2d.component.html',
    styleUrls: ['./game-2d.component.scss'],
    providers: [UnsubscriberService],
    changeDetection: ChangeDetectionStrategy.Eager,
    encapsulation: ViewEncapsulation.None,   // the game's stylesheet has to reach these elements
    standalone: false
})
export class Game2dComponent implements OnInit, OnDestroy {

  gameId = '';
  game?: GameData;

  /** Ids of the nodes this viewer has opened with a Toggle node (a popup, a details block). */
  private opened = new Set<string>();
  private cssLink?: HTMLLinkElement;

  constructor(private signalR: SignalrService,
              private router: Router,
              private zone: NgZone,
              private route: ActivatedRoute,
              private unsubscriber: UnsubscriberService,
              private general: GeneralService,
              private voice: VoiceService,
              public i18n: I18nService,
              private alerts: TurnAlertService,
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

    this.fetch();
  }

  ngOnDestroy() {
    this.signalR.hubConnection?.off('GameUpdated');
    this.signalR.hubConnection?.off('GameDeleted');
    this.signalR.unwatchGame(this.gameId);
    this.voice.leave();
    this.cssLink?.remove();
  }

  private fetch() {
    this.dal.getGameById(this.gameId).subscribe(game => {
      if (!game) { this.router.navigate([RouteNames.GamesList]); return; }
      this.show(game);
    });
  }

  /** The game's stylesheet has arrived: until then the screen stays hidden (no unstyled flash). */
  cssReady = false;

  /** The invite sheet (a link and a QR code to this table) is open. */
  inviting = false;
  /** The sheet that shows this table on a TV is open. */
  tvs = false;

  /** The screen itself says where the voice controls go (a "voice" node). */
  voiceInScreen = false;

  private show(game: GameData) {
    this.game = game;
    this.alerts.seen(game);
    this.voiceInScreen = JSON.stringify(game.screen || []).includes('"type":"voice"');
    if (!game.css) this.cssReady = true;
    if (game.css && !this.cssLink) {
      this.cssLink = document.createElement('link');
      this.cssLink.rel = 'stylesheet';
      this.cssLink.href = GAMES_BASE + game.css;
      this.cssLink.onload = this.cssLink.onerror = () => this.zone.run(() => this.cssReady = true);
      document.head.appendChild(this.cssLink);
    }
  }

  /** The seat this user holds in the game, if any. */
  get mySeat(): string {
    const me = this.general.User?.id;
    return this.game?.players?.find(p => p.type === 'HUMAN' && !!me && p.user?.id === me)?.id || '';
  }

  // ---- one node -> one element ----
  kind(n: UiNode): string { return n.type === 'button' || n.type === 'image' || n.type === 'voice' ? n.type : 'box'; }

  cls(n: UiNode): string {
    const c = ['t-' + (n.type || 'text')];
    (n.style || '').split(' ').filter(s => s).forEach(s => c.push('s-' + s));
    if (n.class) c.push(n.class);
    if (n.id && this.opened.has(n.id)) c.push('open');
    return c.join(' ');
  }

  css(n: UiNode): {[k: string]: string} {
    const s: {[k: string]: string} = {};
    if (n.color) s['color'] = '#' + n.color;
    if (n.bg) s['background'] = '#' + n.bg;
    if (n.size && n.type !== 'space') s['font-size'] = n.size + 'px';
    if (n.size && n.type === 'space') s['height'] = n.size + 'px';
    for (const k in (n.vars || {})) s['--' + k] = n.vars![k];
    return s;
  }

  src(url?: string): string { return url ? GAMES_BASE + url : ''; }

  click(n: UiNode, ev: Event) {
    if (n.toggle) {
      ev.stopPropagation();
      if (!this.opened.delete(n.toggle)) this.opened.add(n.toggle);
      // closing a node closes what was opened inside it (ids that continue its id after a dot)
      else for (const id of [...this.opened]) if (id.startsWith(n.toggle + '.')) this.opened.delete(id);
      return;
    }
    if (!n.action || n.disabled) return;
    ev.stopPropagation();
    if (n.action.startsWith('@')) this.platform(n.action, n.args || {});
    else if (this.mySeat) this.signalR.executeActionArgs(this.gameId, this.mySeat, n.action, n.args || {});
  }

  // Actions that are the platform's, not the game's: seats, start, inviting, leaving the view.
  private platform(action: string, args: {[k: string]: string}) {
    const user = this.general.User!;
    switch (action) {
      case '@back':  this.router.navigate([RouteNames.GamesList]); break;
      case '@invite': this.inviting = true; break;
      case '@tv': this.tvs = true; break;
      case '@join':  this.dal.joinGame(this.gameId, args['seat'], user, 'HUMAN').subscribe(); break;
      case '@ai':    this.dal.joinGame(this.gameId, args['seat'], null, 'AI').subscribe(); break;
      case '@leave': this.dal.joinGame(this.gameId, args['seat'], null, 'EMPTY_SEAT').subscribe(); break;
      case '@voice': this.dal.setVoice(this.gameId, args['on'] === '1', false).subscribe(); break;
      case '@option': this.dal.setOption(this.gameId, args['name'], args['value']).subscribe(); break;
      case '@start':
      case '@restart':
        this.dal.setupGame(this.gameId, user.id).subscribe(() => this.dal.startGame(this.gameId).subscribe());
        break;
    }
  }
}
