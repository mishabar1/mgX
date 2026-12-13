import {Injectable} from '@angular/core';
import {Router, RouterStateSnapshot, ActivatedRouteSnapshot, CanActivate} from '@angular/router';
import {Observable} from 'rxjs';
import {GeneralService} from './general.service';
import {RouteNames} from '../app-routing.module';

@Injectable({
  providedIn: 'root'
})
export class AuthGuard implements CanActivate {

  constructor(private router: Router,private generalService:GeneralService) {
  }

  // Nobody signed in: the login, which goes on to the page that was asked for (an invitation link).
  canActivate(route: ActivatedRouteSnapshot, state: RouterStateSnapshot): boolean {
    if(!this.generalService.User){
      this.router.navigate([RouteNames.Home], {queryParams: {next: state.url}});
      return false;
    }

    return true;
  }

}
