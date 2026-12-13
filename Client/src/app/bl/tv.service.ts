import {Injectable} from '@angular/core';

// =====================================================================================
// TV MODE. One big screen shows the table to the room, the players hold their phones. A screen
// becomes a TV from the login page ("Use this screen as a TV"): it signs in as a TV of its own,
// which holds no seat, so it is shown what every watcher may see and nobody's secrets. While it
// is a TV (kept on this device until it signs out) the page wears the class "tv" (the UI kit's
// screens are drawn larger) and every game page shows, in a corner, a QR code of its own link
// for the phones in the room (comps/tv-corner).
// =====================================================================================
@Injectable({providedIn: 'root'})
export class TvService {

  get on(): boolean {
    try { return localStorage.getItem('mgx.tv') === '1'; } catch { return false; }
  }

  set(on: boolean) {
    try { if (on) localStorage.setItem('mgx.tv', '1'); else localStorage.removeItem('mgx.tv'); } catch { /* not kept */ }
    this.apply();
  }

  /** The page's look follows: called at the start, and whenever it changes. */
  apply() {
    document.body.classList.toggle('tv', this.on);
  }
}
