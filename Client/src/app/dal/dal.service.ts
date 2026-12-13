import {Injectable} from '@angular/core';
import { HttpClient } from '@angular/common/http';
// import {EnvironmentParamsService} from '../services/env-params.service';
import {Observable} from 'rxjs';
import {GameData} from '../entities/game.data';
import {environment} from '../../environments/environment';
import {UserData} from '../entities/user.data';

// One creatable game of the server's catalog (BaseGameFlow.GameCatalog). about: one line in en, ru, he.
/** A screen that is a TV now (TV mode), and whether it shows the table asked about. */
export interface TvInfo { id: string; name: string; showing: boolean; }

export interface GameType {
  type: string; label: string; icon: string; image: string; mode: string; players: string; about: string[];
}

// server now returns the signed token alongside the user
export interface LoginResult {
  token: string;
  user: UserData;
}

@Injectable({
  providedIn: 'root'
})
export class DALService{

  private baseGameUrl = environment.serverURL+ '/api/Game';
  private baseUserUrl = environment.serverURL+ '/api/User';

  constructor(private http: HttpClient) {}


  login(name:string): Observable<LoginResult> {
    return this.http.post<LoginResult>(this.baseUserUrl + `/Login`,{name});
  }

  // The language the signed-in user reads 2D games in (kept on the server, with the user).
  setLang(lang: string): Observable<any> {
    return this.http.post<any>(this.baseUserUrl + `/SetLang`, {lang});
  }

  getGameById(gameId:string): Observable<GameData> {
    return this.http.get<GameData>(this.baseGameUrl + `/GetGameByID?GameId=${gameId}`);
  }

  getGamesList(): Observable<any> {
    return this.http.get<any>(this.baseGameUrl + `/GetGamesList`);
  }

  // The catalog of creatable games: the client builds its new-game shelf from it, so adding a
  // game needs no client change.
  getGameTypes(): Observable<GameType[]> {
    return this.http.get<GameType[]>(this.baseGameUrl + `/GameTypes`);
  }

  createGame(userId:string,gameType:string): Observable<GameData> {
    return this.http.post<GameData>(this.baseGameUrl + `/CreateGame`, {userId,gameType});
  }
  setupGame(gameId:string,userId:string): Observable<GameData> {
    return this.http.post<GameData>(this.baseGameUrl + `/SetupGame`, {gameId,userId});
  }
  startGame(gameId:string): Observable<GameData> {
    return this.http.post<GameData>(this.baseGameUrl + `/StartGame`, {gameId});
  }
  deleteGame(gameId:string): Observable<GameData> {
    return this.http.post<GameData>(this.baseGameUrl + `/DeleteGame`, {gameId});
  }
  // Remove every finished game on the server. One request, not one per game - the server removes them,
  // saves once, then broadcasts a GameDeleted for each so open views bounce back to the list.
  deleteFinishedGames(): Observable<{deleted: number}> {
    return this.http.post<{deleted: number}>(this.baseGameUrl + `/DeleteFinishedGames`, {});
  }
  undoGame(gameId:string): Observable<any> {
    return this.http.post<any>(this.baseGameUrl + `/UndoGame`, {gameId});
  }




  executeAction(GameId: string, PlayerId: string, ActionId: string, ItemId: string, ClientX: number, ClientY: number): Observable<any> {
    const data = {
      GameId, PlayerId, ActionId, ItemId, ClientX, ClientY
    }
    return this.http.post<any>(this.baseGameUrl + `/ExecuteAction`, data);
  }

  // Invoke a game action from a UI (the DM's HTML console) with key/value params instead of a
  // clicked 3D item. `args` is sent as `Args` and read server-side from ExecuteActionData.args.
  executeActionArgs(GameId: string, PlayerId: string, ActionId: string, Args: {[k: string]: string}): Observable<any> {
    return this.http.post<any>(this.baseGameUrl + `/ExecuteAction`, { GameId, PlayerId, ActionId, ItemId: '', Args });
  }

  joinGame(gameId: string, playerId: string, user: UserData|null, type: string) {
    return this.http.post<GameData>(this.baseGameUrl + `/JoinGame`, {gameId,playerId,user,type});
  }

  // Toggle the game's voice-chat settings (enabled at all, and whether spectators may join).
  // TV mode: the TVs that are on, and showing a table on one (or taking it off).
  tvs(gameId: string): Observable<TvInfo[]> {
    return this.http.get<TvInfo[]>(this.baseGameUrl + `/Tvs?gameId=${gameId}`);
  }
  showOnTv(gameId: string, tvId: string, show: boolean): Observable<any> {
    return this.http.post<any>(this.baseGameUrl + `/ShowOnTv`, {gameId, tvId, show});
  }

  setVoice(gameId: string, enabled: boolean, spectators: boolean): Observable<any> {
    return this.http.post<any>(this.baseGameUrl + `/SetVoice`, {gameId, enabled, spectators});
  }

  // Toggle the game's "show player heads" setting (saved on the game).
  setShowHeads(gameId: string, enabled: boolean): Observable<any> {
    return this.http.post<any>(this.baseGameUrl + `/SetShowHeads`, {gameId, enabled});
  }

  // One of the game's own options, set from its waiting room (the server decides what it accepts).
  setOption(gameId: string, name: string, value: string): Observable<any> {
    return this.http.post<any>(this.baseGameUrl + `/SetOption`, {gameId, name, value});
  }

  // Choose the card back for card games (saved on the game).
  setCardBack(gameId: string, value: string): Observable<any> {
    return this.http.post<any>(this.baseGameUrl + `/SetCardBack`, {gameId, value});
  }
}
