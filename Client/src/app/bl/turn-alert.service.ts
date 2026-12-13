import {Injectable} from '@angular/core';
import {GeneralService} from './general.service';
import {I18nService} from './i18n.service';
import {GameData} from '../entities/game.data';

// =====================================================================================
// TURN ALERTS. The server marks each seat that has to act now ("act:<seat>" = "1", written with
// "what now" before every update; a viewer is sent only their own). When that becomes true for
// one of this user's seats, and the user is not looking at the page (another tab, another app),
// the page calls them back: a short chime, the tab's title blinks "Your turn" until they come
// back, and a system notification if the browser allows them. A phone also vibrates.
// On by default; the bell on the games list (and the stage view's settings) turns it off and on,
// kept per device. Turning it on asks the browser for permission to notify.
// =====================================================================================
@Injectable({providedIn: 'root'})
export class TurnAlertService {

  private mine = new Map<string, boolean>();   // per game: was it this user's turn at the last update
  private blink?: ReturnType<typeof setInterval>;
  private title = '';
  private audio?: AudioContext;

  constructor(private general: GeneralService, private i18n: I18nService) {
    document.addEventListener('visibilitychange', () => { if (!document.hidden) this.stopBlink(); });
    window.addEventListener('focus', () => this.stopBlink());
  }

  get on(): boolean {
    try { return localStorage.getItem('mgx.alerts') !== '0'; } catch { return true; }
  }

  setOn(on: boolean) {
    try { localStorage.setItem('mgx.alerts', on ? '1' : '0'); } catch { /* not kept: still on for now */ }
    if (on && 'Notification' in window && Notification.permission === 'default') Notification.requestPermission().catch(() => {});
  }

  /** A new state of a game this page shows. The first one only sets where things stand. */
  seen(game: GameData) {
    const me = this.general.User?.id;
    const seats = (game.players || []).filter(p => !!me && p.user?.id === me);
    const now = String(game.gameStatus) === 'PLAY' && seats.some(p => game.attributes?.['act:' + p.id] === '1');
    const before = this.mine.get(game.id);
    this.mine.set(game.id, now);
    if (now && before === false && this.on) this.alert(game, seats.map(p => game.attributes?.['now:' + p.id]).find(l => !!l));
  }

  private alert(game: GameData, line?: string) {
    // the browser vibrates only once the page has been touched
    if ((navigator as any).userActivation?.hasBeenActive) navigator.vibrate?.(180);
    if (!document.hidden && document.hasFocus()) return;   // looking at it: the screen says it
    this.chime();
    this.startBlink();
    if ('Notification' in window && Notification.permission === 'granted') {
      try {
        const n = new Notification(this.i18n.t('alert.turn'), {body: line || this.i18n.t('alert.body'), tag: 'mgx-turn-' + game.id});
        n.onclick = () => { window.focus(); n.close(); };
      } catch { /* this browser notifies only from a service worker */ }
    }
  }

  private startBlink() {
    if (this.blink) return;
    this.title = document.title;
    const mark = '● ' + this.i18n.t('alert.turn');
    this.blink = setInterval(() => document.title = document.title === mark ? this.title : mark, 1000);
    document.title = mark;
  }

  private stopBlink() {
    if (!this.blink) return;
    clearInterval(this.blink);
    this.blink = undefined;
    document.title = this.title;
  }

  /** Two short rising notes. */
  private chime() {
    try {
      this.audio ??= new AudioContext();
      const t = this.audio.currentTime;
      [660, 880].forEach((f, i) => {
        const o = this.audio!.createOscillator(), g = this.audio!.createGain();
        o.frequency.value = f;
        g.gain.setValueAtTime(0.12, t + i * 0.16);
        g.gain.exponentialRampToValueAtTime(0.0001, t + i * 0.16 + 0.3);
        o.connect(g).connect(this.audio!.destination);
        o.start(t + i * 0.16);
        o.stop(t + i * 0.16 + 0.3);
      });
    } catch { /* no sound on this device */ }
  }
}
