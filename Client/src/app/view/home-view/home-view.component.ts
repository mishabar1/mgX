import {Component, ChangeDetectionStrategy} from '@angular/core';
import {ActivatedRoute, Router} from '@angular/router';
import {RouteNames} from '../../app-routing.module';
import {SignalrService} from '../../services/SignalrService';
import {DALService} from '../../dal/dal.service';
import {GeneralService} from '../../bl/general.service';
import {I18nService, LANGS, Lang} from '../../bl/i18n.service';
import {TvService} from '../../bl/tv.service';

// The way in: a name, and the language. A link to a table (an invitation) comes here with
// ?next=<that page> when nobody is signed in, and goes on to it after the login.
@Component({
    selector: 'app-home-view',
    templateUrl: './home-view.component.html',
    styleUrls: ['./home-view.component.scss'],
    changeDetection: ChangeDetectionStrategy.Eager,
    standalone: false
})
export class HomeViewComponent {

  usernameModel = "";
  error = "";
  langs = LANGS;
  private picked?: Lang;   // a language chosen here, before the login

  constructor(private router: Router,
              private generalService: GeneralService,
              private signalRService: SignalrService,
              private route: ActivatedRoute,
              public i18n: I18nService,
              private tv: TvService,
              private dalService: DALService) {
    this.usernameModel = generalService.User ? generalService.User.name! : "";
    this.i18n.apply();
  }

  pickLang(lang: Lang) {
    this.picked = lang;
    this.i18n.set(lang);
  }

  /** This screen is a TV: it signs in as a TV of its own (no seat, nobody's secrets) and shows the tables to the room. */
  asTv() {
    this.usernameModel = 'TV ' + (100 + Math.floor(Math.random() * 900));
    this.login(true);
  }

  login(tv = false) {
    if (!this.usernameModel.trim()) return;   // the server rejects a blank name with a 400
    this.error = "";

    this.dalService.login(this.usernameModel).subscribe({
      next: res => {
        // token + user, kept in localStorage for next time
        this.generalService.setAuth(res.token, res.user);
        this.tv.set(tv);
        if (this.picked) this.i18n.set(this.picked);   // the language chosen here becomes the user's
        else this.i18n.apply();                        // otherwise the user's own
        this.signalRService.startConnection(res.user.id);

        const next = this.route.snapshot.queryParamMap.get('next');
        if (tv) this.router.navigate([RouteNames.Tv]);   // a TV waits on its own screen for a table
        else this.router.navigateByUrl(next && next.startsWith('/') ? next : '/' + RouteNames.GamesList);
      },
      error: err => {
        this.error = err?.error?.error || this.i18n.t('home.error');
      }
    });
  }
}
