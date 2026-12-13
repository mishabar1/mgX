import { Injectable } from '@angular/core';
import * as signalR from "@microsoft/signalr"
import {environment} from '../../environments/environment';
import { Observable, Subject } from 'rxjs';
import {V3} from '../entities/V3';
import {GeneralService} from '../bl/general.service';
@Injectable({
  providedIn: 'root'
})
export class SignalrService {
  hubConnection!: signalR.HubConnection

  static singletone:SignalrService;
  constructor(private general: GeneralService) {
    SignalrService.singletone = this;
  }
  startConnection (userId:string) {
    // The hub is [Authorize]d now, so a connection without a token is refused at the handshake.
    // Bail early rather than opening a socket that can only fail.
    if (!this.general.Token) { console.warn('[signalr] no token — not connecting'); return; }

    // startConnection is reachable twice (app boot and again after login). Stopping the previous
    // connection first stops it leaking an open socket with its handlers still attached.
    if (this.hubConnection) { this.hubConnection.stop().catch(() => { }); }

    this.hubConnection = new signalR.HubConnectionBuilder()
      .withUrl(environment.serverURL+ '/notifications', {
        // sends ?access_token=... on the handshake; the server reads it for the hub path
        accessTokenFactory: () => this.general.Token || ''
      })
      .withAutomaticReconnect()
      .build();

    // A reconnect gets a NEW connection id, so the old one's group membership is gone. Re-register
    // or this connection silently drops out of its user group for the rest of the session.
    this.hubConnection.onreconnected(() => {
      console.log('[signalr] reconnected');
      this.hubConnection.send('SetConnectionIDUser', userId).catch(() => { });
      // Group membership is per CONNECTION and a reconnect gets a brand new connection id, so
      // every watch is gone. Without this the view stays mounted and looks fine but never
      // receives another update for the rest of the session.
      this.restoreWatches();

      // Re-subscribing is not enough: every update sent WHILE we were down is gone for good.
      // SignalR replays nothing. Tell the views to refetch authoritative state.
      this.reconnectedSubject.next();
      this.connectedSubject.next();
      this.reloadIfNewVersion();
    });

    this.hubConnection
      .start()
      .then(() => {
        console.log('Connection started');
        this.hubConnection.send('SetConnectionIDUser', userId);
        this.connectedSubject.next();
        // A view can already be mounted when the socket (re)opens — e.g. startConnection runs
        // again after login while a component is up. Re-assert whatever it asked to watch.
        this.restoreWatches();
      })
      .catch(err => console.log('Error while starting connection: ' + err))

  }

  /**
   * Close the hub connection and forget it. Signing out has to drop the socket: it was opened
   * with the previous user's token and is still in that user's group, so leaving it up would
   * keep delivering their updates to whoever logs in next.
   */
  stopConnection() {
    const conn = this.hubConnection;
    this.hubConnection = undefined as any;
    this.watchedGameId = null;      // the new socket must not inherit the old user's watches
    this.watchingLobby = false;
    conn?.stop().catch(() => { });
  }

  // ------------------------------------------------------------------------------------
  // UPDATE SUBSCRIPTIONS
  //
  // The server used to push every game's full state to every client (Clients.All) and each
  // view threw away everything but its own game — so a phone sitting in the lobby was
  // parsing and diffing ~200 KB Small World payloads it could not use. Now a view declares
  // what it is looking at and the server sends nothing else:
  //   watchGame(id) — game-play / game-setup: full GameUpdated for THAT game only
  //   watchLobby()  — games-list: GamesUpdated / GameDeleted list pings only
  //
  // Tracked here (not in the components) because a reconnect silently drops every group
  // membership and these are what have to be re-asserted. See NotificationHub.
  // ------------------------------------------------------------------------------------
  private watchedGameId: string | null = null;
  private watchingLobby = false;

  // A watch asked for while the socket is still opening (every page load) or reconnecting is only
  // recorded: restoreWatches() asserts it once the connection is up. Sending it now would fail
  // and log a warning for nothing; a new connection is in no group, so there is nothing to leave.
  private get connected(): boolean { return this.hubConnection?.state === 'Connected'; }

  watchGame(gameId: string | null) {
    if (!gameId) return;
    // Defensive: leave a previous game if a view forgot to (or navigation raced).
    if (this.watchedGameId && this.watchedGameId !== gameId) this.unwatchGame(this.watchedGameId);
    this.watchedGameId = gameId;
    if (this.connected) this.send('WatchGame', gameId);
  }

  unwatchGame(gameId?: string | null) {
    const id = gameId || this.watchedGameId;
    if (!id) return;
    if (this.watchedGameId === id) this.watchedGameId = null;
    if (this.connected) this.send('UnwatchGame', id);
  }

  watchLobby() {
    this.watchingLobby = true;
    if (this.connected) this.send('WatchLobby');
  }

  unwatchLobby() {
    this.watchingLobby = false;
    if (this.connected) this.send('UnwatchLobby');
  }

  // ------------------------------------------------------------------------------------
  // RECONNECT RESYNC
  //
  // `withAutomaticReconnect()` restores the SOCKET, not the messages missed while it was down.
  // Any GameUpdated pushed during the gap is lost, so the board silently sits at whatever it
  // showed when the connection dropped — with no error and no indication anything is stale.
  // Views subscribe here and refetch once, which is the only way back to a known-good state.
  // ------------------------------------------------------------------------------------
  private readonly reconnectedSubject = new Subject<void>();

  // A deploy restarts the server, and the socket comes back to the new one. A page that stayed open
  // keeps the old app and the old stylesheets while the server already sends the new screens: when
  // the server's page names another app bundle than the one running here, load the new version.
  private reloadIfNewVersion() {
    const mine = Array.from(document.scripts).map(s => s.src).find(s => /\/main-[\w-]+\.js$/.test(s));
    fetch('/', {cache: 'no-store'}).then(r => r.text()).then(html => {
      const theirs = html.match(/main-[\w-]+\.js/)?.[0];
      if (mine && theirs && !mine.endsWith('/' + theirs)) location.reload();
    }).catch(() => { /* the server is still starting: the next reconnect asks again */ });
  }
  readonly reconnected$: Observable<void> = this.reconnectedSubject.asObservable();
  /** The socket is open: after the first connect and after every reconnect. */
  private readonly connectedSubject = new Subject<void>();
  readonly connected$: Observable<void> = this.connectedSubject.asObservable();

  /** Re-assert the current watches on a brand new connection (fresh start or reconnect). */
  private restoreWatches() {
    if (this.watchingLobby) this.send('WatchLobby');
    if (this.watchedGameId) this.send('WatchGame', this.watchedGameId);
  }

  /**
   * Fire-and-forget send that survives a closed / reconnecting connection.
   * `HubConnection.send` REJECTS when the connection isn't in the Connected state, and no call
   * site here ever attached a catch — so a click during a reconnect produced an unhandled
   * rejection instead of a no-op.
   */
  private send(method: string, ...args: any[]) {
    this.hubConnection?.send(method, ...args)
      .catch(err => console.warn('[signalr] %s not sent:', method, err));
  }

  executeAction(gameId: string, playerId: string, itemId: string, actionId: string, dragTargetItemId: string, point: V3){
    const data = {
      gameId,
      playerId,
      itemId,
      actionId,
      dragTargetItemId,
      point
    }
    this.send("ExecuteAction", data);
  }

  // Live presence (mg.presence.ts): my pointer / head / hands, relayed to the others in the game.
  // Sent ten times a second, so while the connection is down it is dropped without a word.
  sendPresence(gameId: string, pose: any) {
    if (this.connected) this.send('Presence', gameId, pose);
  }

  // Invoke an action from a UI (the DM console) with key/value params instead of a clicked
  // 3D item — server reads these from ExecuteActionData.args.
  executeActionArgs(gameId: string, playerId: string, actionId: string, args: {[k: string]: string}) {
    this.send("ExecuteAction", { gameId, playerId, itemId: '', actionId, args });
  }

  // ---- voice chat (WebRTC) signaling ----
  joinVoice(gameId: string, userName: string) {
    this.send('JoinVoice', gameId, userName);
  }
  leaveVoice(gameId: string) {
    this.send('LeaveVoice', gameId);
  }
  voiceSignal(targetConnectionId: string, data: any) {
    this.send('VoiceSignal', targetConnectionId, data);
  }
  sendTranscript(gameId: string, userName: string, text: string) {
    this.send('SendTranscript', gameId, userName, text);
  }

}
