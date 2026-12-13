import { NgModule, inject, provideAppInitializer } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { BrowserModule } from '@angular/platform-browser';
import { FormsModule } from '@angular/forms';
import { AppRoutingModule } from './app-routing.module';
import { AppComponent } from './app.component';
import {ButtonModule} from 'primeng/button';
import {CheckboxModule} from 'primeng/checkbox';
import { HTTP_INTERCEPTORS, provideHttpClient, withInterceptorsFromDi, withXhr } from '@angular/common/http';
import {AuthInterceptor} from './bl/auth.interceptor';
import {GamePlayComponent} from './view/game-play/game-play.component';
import {HomeViewComponent} from './view/home-view/home-view.component';
import { GamesListComponent } from './view/games-list/games-list.component';
import { GameSetupComponent } from './view/game-setup/game-setup.component';
import {NgxJsonViewerModule} from 'ngx-json-viewer';
import { EditorComponent } from './view/editor/editor.component';
import {TooltipModule} from "primeng/tooltip";
import {InputNumberModule} from "primeng/inputnumber";
import {ConfirmDialogModule} from 'primeng/confirmdialog';
import {ConfirmationService} from 'primeng/api';
import {DebugViewComponent} from "./comps/debug-view/debug-view.component";
import { providePrimeNG } from 'primeng/config';
import Aura from '@primeuix/themes/aura';
import { DALService } from './dal/dal.service';
import { GeneralService } from './bl/general.service';
import { TPipe } from './bl/i18n.service';
import { InviteSheetComponent } from './comps/invite-sheet/invite-sheet.component';
import { Game2dComponent } from './view/game-2d/game-2d.component';
import { TvComponent } from './view/tv/tv.component';
import { TvSheetComponent } from './comps/tv-sheet/tv-sheet.component';
import { StagePanelComponent } from './comps/stage-panel/stage-panel.component';
import { GameStageComponent } from './view/game-stage/game-stage.component';
import { VoicePanelComponent } from './comps/voice-panel/voice-panel.component';

// A login saved in this browser is only a name; the server may not have that user (its user list
// can be newer than the browser's copy), and it gives seats only to users it knows. So before the
// app starts, the saved name is signed in again: the server answers with its own user and a fresh
// token. If that fails, the saved login is dropped and the app opens on the login screen.
function restoreLogin(): Promise<void> {
  const general = inject(GeneralService);
  const dal = inject(DALService);
  let name = '';
  try { name = JSON.parse(localStorage.getItem('user') || 'null')?.name || ''; } catch { }
  if (!name) return Promise.resolve();
  return firstValueFrom(dal.login(name)).then(
    res => general.setAuth(res.token, res.user),
    () => general.clearAuth());
}

@NgModule({ declarations: [
        AppComponent,
        HomeViewComponent,
        GamesListComponent,
        GameSetupComponent,
        GamePlayComponent,
        EditorComponent,
        DebugViewComponent,
        Game2dComponent,
        TvComponent,
        TvSheetComponent,
        StagePanelComponent,
    GameStageComponent,
        VoicePanelComponent,
        InviteSheetComponent,
        TPipe
    ],
    bootstrap: [AppComponent], imports: [BrowserModule,
        FormsModule,
        AppRoutingModule,
        ButtonModule,
        CheckboxModule,
        NgxJsonViewerModule,
        TooltipModule,
        ConfirmDialogModule,
        InputNumberModule], providers: [
        provideAppInitializer(restoreLogin),
        { provide: HTTP_INTERCEPTORS, useClass: AuthInterceptor, multi: true },
        provideHttpClient(withXhr(), withInterceptorsFromDi()),
        providePrimeNG({ theme: { preset: Aura } }),
        ConfirmationService
    ] })
export class AppModule { }
