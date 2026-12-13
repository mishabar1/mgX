import {Injectable} from '@angular/core';
import {Router, RouterStateSnapshot, ActivatedRouteSnapshot, CanActivate} from '@angular/router';
import {Observable} from 'rxjs';
import {GeneralService} from './general.service';
import {RouteNames} from '../app-routing.module';
import {TvService} from './tv.service';

@Injectable({
  providedIn: 'root'
})
export class AuthGuard implements CanActivate {

  constructor(private router: Router,private generalService:GeneralService, private tv: TvService) {
  }

  // Nobody signed in: the login, which goes on to the page that was asked for (an invitation link).
  canActivate(route: ActivatedRouteSnapshot, state: RouterStateSnapshot): boolean {
    if(!this.generalService.User){
      this.router.navigate([RouteNames.Home], {queryParams: {next: state.url}});
      return false;
    }
    // A TV has no games list (a table it showed was deleted, say): it goes back to its own screen.
    if (this.tv.on && route.routeConfig?.path === RouteNames.GamesList) {
      this.tv.idle();
      return false;
    }

    return true;
  }

}
