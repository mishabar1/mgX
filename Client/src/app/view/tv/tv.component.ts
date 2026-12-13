import {ChangeDetectionStrategy, Component, OnInit} from '@angular/core';
import {Router} from '@angular/router';
import {GeneralService} from '../../bl/general.service';
import {I18nService} from '../../bl/i18n.service';
import {TvService} from '../../bl/tv.service';
import {SignalrService} from '../../services/SignalrService';
import {RouteNames} from '../../app-routing.module';

// A TV's own screen (bl/tv.service.ts): its name, large, and how to send it a table. It stays here
// until a host adds it in a table's waiting room.
@Component({
    selector: 'app-tv',
    template: `
      <div class="ui ui-page tv-home" [attr.dir]="i18n.dir">
        <div class="ui-frame">
          <div class="ui-center">
            <div class="ui-logo">MG<span>X</span></div>
            <div class="ui-label">{{ 'tv.this' | t }}</div>
            <div class="ui-big tv-name">{{ name }}</div>
            <div class="ui-p">{{ 'tv.wait' | t }}</div>
          </div>
          <button class="ui-link tv-out" (click)="signOut()">{{ 'list.signout' | t }}</button>
        </div>
      </div>`,
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class TvComponent implements OnInit {
  name = '';

  constructor(public i18n: I18nService, private tv: TvService, private general: GeneralService,
              private signalR: SignalrService, private router: Router) {}

  ngOnInit() {
    this.name = this.general.User?.name || 'TV';
    if (!this.tv.on) this.router.navigate([RouteNames.GamesList]);   // a person's screen has its games list instead
  }

  signOut() {
    this.signalR.stopConnection();
    this.general.clearAuth();
    this.tv.set(false);
    this.router.navigate([RouteNames.Home]);
  }
}
