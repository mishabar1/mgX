import {ChangeDetectionStrategy, Component, OnDestroy} from '@angular/core';
import {NavigationEnd, Router} from '@angular/router';
import {Subscription, filter} from 'rxjs';
import {toDataURL} from 'qrcode';
import {I18nService} from '../../bl/i18n.service';
import {TvService} from '../../bl/tv.service';

// On a TV (bl/tv.service.ts), in a corner of every game page: a QR code of that page, for the
// phones in the room. A phone that opens it signs in and lands on the same table: to take a seat
// while the table waits, to play on if it holds one, or to watch.
@Component({
    selector: 'app-tv-corner',
    template: `
      @if (tv.on && qr) {
        <div class="ui ui-layer" [attr.dir]="i18n.dir">
          <div class="tv-corner">
            <img [src]="qr" alt="QR code">
            <div class="ui-label">{{ 'tv.scan' | t }}</div>
          </div>
        </div>
      }`,
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class TvCornerComponent implements OnDestroy {
  qr = '';
  private sub: Subscription;

  constructor(public tv: TvService, public i18n: I18nService, router: Router) {
    this.sub = router.events.pipe(filter(e => e instanceof NavigationEnd)).subscribe(() => this.show());
    this.show();
  }

  private show() {
    const game = /^\/(game-setup|game-2d|game-stage|game-play)\/[^/]+$/.test(location.pathname);
    this.qr = '';
    if (game) toDataURL(location.origin + location.pathname, {margin: 1, width: 320}).then(d => this.qr = d);
  }

  ngOnDestroy() { this.sub.unsubscribe(); }
}
