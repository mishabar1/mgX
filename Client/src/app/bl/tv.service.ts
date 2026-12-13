import {Injectable, NgZone} from '@angular/core';
import {Router} from '@angular/router';
import {SignalrService} from '../services/SignalrService';
import {DALService} from '../dal/dal.service';
import {GeneralService} from './general.service';
import {RouteNames} from '../app-routing.module';

// =====================================================================================
// TV MODE. One big screen shows the table to the room, the players hold their phones; nobody
// touches the TV. A screen becomes a TV from the login page ("Use this screen as a TV"): it signs
// in as a TV of its own ("TV 123"), which holds no seat, so it is shown what any watcher may see
// and nobody's secrets. It waits on its own screen (view/tv) until a host, in a table's waiting
// room, adds it (comps/tv-sheet); then it goes to that table and follows it - the waiting room,
// the game, the next game - until the host takes it off. While it is a TV (kept on this device
// until it signs out) the page wears the class "tv": nothing to press, nothing to scroll, the
// screens drawn larger. The server keeps the TVs that are on and the table each shows
// (NotificationHub.BeTv, GameController.Tvs / ShowOnTv).
// =====================================================================================
@Injectable({providedIn: 'root'})
export class TvService {

  private showing: string | null = null;   // the table this TV shows

  constructor(private signalR: SignalrService, private router: Router, private dal: DALService,
              private general: GeneralService, private zone: NgZone) {
    signalR.connected$.subscribe(() => this.hello());
  }

  get on(): boolean {
    try { return localStorage.getItem('mgx.tv') === '1'; } catch { return false; }
  }

  set(on: boolean) {
    try { if (on) localStorage.setItem('mgx.tv', '1'); else localStorage.removeItem('mgx.tv'); } catch { /* not kept */ }
    this.apply();
    if (on) this.hello();
  }

  /** The page's look follows: called at the start, and whenever it changes. */
  apply() {
    document.body.classList.toggle('tv', this.on);
  }

  /** On every connect: tell the server this screen is a TV and what it shows, and listen for where the host sends it. */
  private hello() {
    const hub = this.signalR.hubConnection;
    if (!this.on || !hub) return;
    hub.off('TvShow');
    hub.on('TvShow', (gameId: string | null) => this.zone.run(() => this.show(gameId)));
    hub.invoke('BeTv', this.general.User?.name || 'TV', this.showing).catch(() => { /* said again on the next connect */ });
  }

  /** Go to the table the host sent: its waiting room, or the game when it runs; with none, the TV's own screen. */
  show(gameId: string | null) {
    this.showing = gameId;
    if (!gameId) { this.router.navigate([RouteNames.Tv]); return; }
    this.dal.getGameById(gameId).subscribe(g => {
      if (!g) { this.idle(); return; }
      const s = String(g.gameStatus), runs = s === 'PLAY' || s === 'ENDED';
      this.router.navigate([g.mode === '2D' ? RouteNames.Game2d : runs ? RouteNames.GamePlay : RouteNames.GameSetup, gameId]);
    });
  }

  /** The TV is on its own screen, showing no table (the table was deleted, or it was never sent one). */
  idle() {
    this.showing = null;
    this.router.navigate([RouteNames.Tv]);
    this.hello();
  }
}
