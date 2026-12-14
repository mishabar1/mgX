import {ChangeDetectionStrategy, Component, ElementRef, NgZone, OnDestroy, OnInit, ViewEncapsulation} from '@angular/core';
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
//
// A MAP THAT MOVES: an element with the class "ui-pan" is a window onto its first child (a map the
// server sized), which the viewer may drag, pinch and wheel-zoom. It is view state only: the server
// is not told. Until the viewer moves it, the map is fitted to the window (again after each update);
// "@fit" fits it again; an element with the class "ui-focus" that appears in it is zoomed onto, and
// when it goes the map fits again (unless the viewer moved it meanwhile). A drag swallows its click.
// =====================================================================================

/** Where one moving map stands: its scale and offset, and who decides them now. */
interface Pan { mode: 'fit' | 'focus' | 'user'; s: number; x: number; y: number; focus: string; }
const PAN_MAX_FIT = 1.25, PAN_MIN = 0.15, PAN_MAX = 3;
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
              private dal: DALService,
              private host: ElementRef<HTMLElement>) {
  }

  private onResize = () => this.layout();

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
    window.addEventListener('resize', this.onResize);

    this.fetch();
  }

  ngOnDestroy() {
    this.signalR.hubConnection?.off('GameUpdated');
    this.signalR.hubConnection?.off('GameDeleted');
    this.signalR.unwatchGame(this.gameId);
    this.voice.leave();
    this.cssLink?.remove();
    window.removeEventListener('resize', this.onResize);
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
      this.cssLink.onload = this.cssLink.onerror = () => this.zone.run(() => { this.cssReady = true; setTimeout(() => this.layout()); });
      document.head.appendChild(this.cssLink);
    }
    setTimeout(() => this.layout());   // after Angular has drawn the update
  }

  // ---- maps that move (see the header) ----
  private pans = new Map<string, Pan>();
  private bound = new WeakSet<HTMLElement>();

  private layout() {
    this.host.nativeElement.querySelectorAll<HTMLElement>('.ui-pan').forEach(win => {
      const key = win.className;
      let p = this.pans.get(key);
      if (!p) this.pans.set(key, p = {mode: 'fit', s: 1, x: 0, y: 0, focus: ''});
      if (!this.bound.has(win)) { this.bound.add(win); this.bind(win, p); }
      this.place(win, p);
    });
  }

  /** Fit the map, or zoom onto its focus, as its mode says; then draw it where it stands. */
  private place(win: HTMLElement, p: Pan, animate = true) {
    const map = win.firstElementChild as HTMLElement | null;
    if (!map) return;
    const W = win.clientWidth, H = win.clientHeight, w = map.offsetWidth, h = map.offsetHeight;
    if (!W || !H || !w || !h) return;
    const fit = Math.min(W / w, H / h, PAN_MAX_FIT);
    const focus = map.querySelector<HTMLElement>('.ui-focus');
    const key = focus ? focus.getAttribute('style') || 'focus' : '';
    if (focus && key !== p.focus) { p.focus = key; p.mode = 'focus'; }
    if (!focus && p.focus) { p.focus = ''; if (p.mode === 'focus') p.mode = 'fit'; }
    if (p.mode === 'fit') {
      p.s = fit; p.x = (W - w * fit) / 2; p.y = (H - h * fit) / 2;
    } else if (p.mode === 'focus' && focus) {
      const fw = focus.offsetWidth, fh = focus.offsetHeight;
      p.s = Math.max(fit, Math.min(PAN_MAX, W * 0.6 / fw, H * 0.6 / fh));
      p.x = W / 2 - (focus.offsetLeft + fw / 2) * p.s;
      p.y = H / 2 - (focus.offsetTop + fh / 2) * p.s;
    }
    map.style.transition = animate ? 'transform .35s ease' : 'none';
    map.style.transform = `translate(${p.x}px, ${p.y}px) scale(${p.s})`;
  }

  private zoomAt(p: Pan, k: number, mx: number, my: number) {
    const s = Math.min(PAN_MAX, Math.max(PAN_MIN, p.s * k));
    p.x = mx - (mx - p.x) * s / p.s;
    p.y = my - (my - p.y) * s / p.s;
    p.s = s;
    p.mode = 'user';
  }

  /** Drag with one finger or the mouse, pinch with two, zoom with the wheel; a drag swallows the click that ends it. */
  private bind(win: HTMLElement, p: Pan) {
    const down = new Map<number, {x: number, y: number}>();
    let from = {x: 0, y: 0}, moved = false;
    win.addEventListener('pointerdown', e => {
      down.set(e.pointerId, {x: e.clientX, y: e.clientY});
      if (down.size === 1) { from = {x: e.clientX, y: e.clientY}; moved = false; }
    });
    win.addEventListener('pointermove', e => {
      const prev = down.get(e.pointerId);
      if (!prev) return;
      if (down.size === 1) {
        if (!moved && Math.hypot(e.clientX - from.x, e.clientY - from.y) < 6) return;
        moved = true;
        p.mode = 'user';
        p.x += e.clientX - prev.x;
        p.y += e.clientY - prev.y;
      } else {
        const other = [...down.entries()].find(([id]) => id !== e.pointerId)![1];
        const d0 = Math.hypot(prev.x - other.x, prev.y - other.y), d1 = Math.hypot(e.clientX - other.x, e.clientY - other.y);
        const r = win.getBoundingClientRect();
        if (d0 > 0) this.zoomAt(p, d1 / d0, (e.clientX + other.x) / 2 - r.left, (e.clientY + other.y) / 2 - r.top);
        moved = true;
      }
      down.set(e.pointerId, {x: e.clientX, y: e.clientY});
      this.place(win, p, false);
    });
    const up = (e: PointerEvent) => down.delete(e.pointerId);
    win.addEventListener('pointerup', up);
    win.addEventListener('pointercancel', up);
    win.addEventListener('pointerleave', up);
    win.addEventListener('click', e => { if (moved) { e.stopPropagation(); e.preventDefault(); moved = false; } }, true);
    new ResizeObserver(() => this.place(win, p, false)).observe(win);   // the window grows or shrinks (the parts round it change)
    win.addEventListener('wheel', e => {
      e.preventDefault();
      const r = win.getBoundingClientRect();
      this.zoomAt(p, e.deltaY < 0 ? 1.15 : 1 / 1.15, e.clientX - r.left, e.clientY - r.top);
      this.place(win, p, false);
    }, {passive: false});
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
      if (!this.opened.delete(n.toggle)) {
        // one of a group at a time: opening "g/x" closes the other open "g/..." (a chess piece's moves)
        const g = n.toggle.indexOf('/');
        if (g > 0) for (const id of [...this.opened]) if (id.startsWith(n.toggle.slice(0, g + 1))) this.opened.delete(id);
        this.opened.add(n.toggle);
      }
      // closing a node closes what was opened inside it (ids that continue its id after a dot)
      else for (const id of [...this.opened]) if (id.startsWith(n.toggle + '.')) this.opened.delete(id);
      return;
    }
    if (!n.action || n.disabled) return;
    ev.stopPropagation();
    // a move closes the open popups (the sheet it came from), unless its button says "ui-stay" (a + to tap again)
    if (!n.action.startsWith('@') && !(n.class || '').split(' ').includes('ui-stay')) this.opened.clear();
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
      case '@fit': this.pans.forEach(p => { if (p.mode === 'user') p.mode = 'fit'; }); this.layout(); break;
      case '@undo': this.dal.undoGame(this.gameId).subscribe(); break;   // the game says when (a button it shows)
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
