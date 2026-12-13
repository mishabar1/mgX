import {Component, HostBinding, ChangeDetectionStrategy} from '@angular/core';
import {GeneralService} from './bl/general.service';
import {environment} from '../environments/environment';
import {Title} from '@angular/platform-browser';
import {SignalrService} from './services/SignalrService';
import {I18nService} from './bl/i18n.service';
import {TvService} from './bl/tv.service';

@Component({
    selector: 'app-root',
    templateUrl: './app.component.html',
    styleUrls: ['./app.component.scss'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class AppComponent {
  @HostBinding('attr.app-version') appVersionAttr = environment.appVersion;
  constructor(private generalService: GeneralService,
              private titleService:Title,
              private i18n: I18nService,
              tv: TvService,
              private signalRService: SignalrService) {

    this.titleService.setTitle("MGx - v"+environment.appVersion);
    this.i18n.apply();   // the page's language and direction
    tv.apply();          // a TV's screens are drawn larger

    // User is set here only when the saved login was signed in again before the app started
    // (restoreLogin in app.module.ts).
    if (this.generalService.User?.id) {
      this.signalRService.startConnection(this.generalService.User.id);
    }
  }
}
