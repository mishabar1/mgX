import { NgModule } from '@angular/core';
import { RouterModule, Routes } from '@angular/router';
import {GamePlayComponent} from './view/game-play/game-play.component';
import {AuthGuard} from './bl/auth.guard';
import {HomeViewComponent} from './view/home-view/home-view.component';
import {GamesListComponent} from './view/games-list/games-list.component';
import {GameSetupComponent} from './view/game-setup/game-setup.component';
import {EditorComponent} from './view/editor/editor.component';
import {Game2dComponent} from './view/game-2d/game-2d.component';
import {GameStageComponent} from './view/game-stage/game-stage.component';
import {TvComponent} from './view/tv/tv.component';

export enum RouteNames {
  Home = 'home',
  GamesList = 'games-list',
  GameSetup = 'game-setup',
  GamePlay = 'game-play',
  Game2d = 'game-2d',
  GameStage = 'game-stage',
  Tv = 'tv',
  Editor = 'editor',

}

const routes: Routes = [
  { path: '', redirectTo: `/${RouteNames.Home}`, pathMatch: 'full' },

  {
    path: RouteNames.Home,
    component: HomeViewComponent
  },
  {
    path: RouteNames.Editor,
    component: EditorComponent,
    canActivate: [AuthGuard]
  },
  {
    path: RouteNames.GamesList,
    component: GamesListComponent,
    canActivate: [AuthGuard]
  },
  {
    path: `${RouteNames.GameSetup}/:id`,
    component: GameSetupComponent,
    canActivate: [AuthGuard]
  },
  {
    path: `${RouteNames.GamePlay}/:id`,
    component: GamePlayComponent,
    canActivate: [AuthGuard]
  },
  {
    path: `${RouteNames.Game2d}/:id`,
    component: Game2dComponent,
    canActivate: [AuthGuard]
  },
  {
    path: `${RouteNames.GameStage}/:id`,
    component: GameStageComponent,
    canActivate: [AuthGuard]
  },

  {
    path: RouteNames.Tv,
    component: TvComponent,
    canActivate: [AuthGuard]
  },
  { path: '**', redirectTo: `/${RouteNames.Home}` }


];

@NgModule({
  imports: [RouterModule.forRoot(routes)],
  exports: [RouterModule]
})
export class AppRoutingModule { }


