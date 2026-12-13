import { ItemData } from "./item.data";
import { PlayerData } from "./player.data";
import {AssetData} from './asset.data';
import {find} from 'lodash';
import {LocationData} from './location.data';
import type {UiNode} from '../bl/mg.panel3d';

export class GameData {

  id!: string;
  name?: string;
  assets!: { [key: string]: AssetData };
  table!: ItemData;
  attributes: any;
  creatorId?: string;
  currentTurnId?: string;
  gameStatus!: string;
  gameType!: string;
  players!: PlayerData[];
  winners?: PlayerData[];
  minPlayers?: number;   // required occupied seats before the game can start

  mode?: string;         // '3D' (game-play view) | '2D' (game-2d view)
  stage?: boolean;       // a 3D game that the HTML stage view (game-stage) draws as well
  // 2D games: this viewer's whole screen, in their language, and the game's stylesheet.
  screen?: UiNode[];
  css?: string;

  observer!:LocationData;

}

