import {Component, EventEmitter, OnInit, Output, ChangeDetectionStrategy} from '@angular/core';
import {toDataURL} from 'qrcode';
import {I18nService} from '../../bl/i18n.service';

// The invitation to the table on this page: its link and a QR code to point a phone camera at,
// with Copy and (where the device can) Send. Whoever opens the link and is not signed in signs in
// first and lands on this table (AuthGuard keeps the page in ?next=). A layer of its own over any
// screen, in the platform's look (GameContent/games/common/ui.css).
@Component({
    selector: 'app-invite-sheet',
    templateUrl: './invite-sheet.component.html',
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class InviteSheetComponent implements OnInit {
  @Output() closed = new EventEmitter<void>();

  url = location.origin + location.pathname;
  qr = '';
  copied = false;
  canShare = typeof navigator.share === 'function';

  constructor(public i18n: I18nService) {}

  ngOnInit() {
    toDataURL(this.url, {margin: 1, width: 440}).then(d => this.qr = d);
  }

  copy() {
    navigator.clipboard?.writeText(this.url).then(() => this.copied = true);
  }

  share() {
    navigator.share({title: 'MG X', url: this.url}).catch(() => { /* the person closed the share sheet */ });
  }
}
