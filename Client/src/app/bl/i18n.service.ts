import {Injectable, Pipe, PipeTransform} from '@angular/core';
import {GeneralService} from './general.service';
import {DALService} from '../dal/dal.service';

// =====================================================================================
// LANGUAGES. Three of them: English, Russian, Hebrew (which also turns the page right-to-left).
//
// The language belongs to the USER and is kept on the server (UserData.Lang), because the server
// writes every text of a 2D game for the viewer. It is chosen on the games list. This service
// holds the texts of the client's own screens (login, games list, voice controls) and sets the
// direction of the page.
//
// 3D games are English only (CLAUDE.md, "Two modes"): their views ask for 'en' and 'ltr' outright.
// =====================================================================================
export type Lang = 'en' | 'ru' | 'he';
export const LANGS: {code: Lang, label: string}[] = [
  {code: 'en', label: 'English'},
  {code: 'ru', label: 'Русский'},
  {code: 'he', label: 'עברית'},
];

// key -> [en, ru, he]. {0}, {1} are filled from the arguments.
const TEXTS: {[key: string]: [string, string, string]} = {
  'home.name':        ['Enter your name', 'Введите имя', 'הכנס את שמך'],
  'home.login':       ['LOGIN', 'ВОЙТИ', 'כניסה'],
  'home.error':       ['Could not sign in. Is the server running?', 'Не удалось войти. Сервер запущен?', 'הכניסה נכשלה. האם השרת פועל?'],

  'list.hello':       ['Hello, {0}', 'Привет, {0}', 'שלום, {0}'],
  'list.signout':     ['Sign out', 'Выйти', 'יציאה'],
  'list.yours':       ['Your games', 'Ваши игры', 'המשחקים שלך'],
  'list.deleteAll':   ['Delete all', 'Удалить все', 'מחק הכול'],
  'list.settings':    ['Settings', 'Настройки', 'הגדרות'],
  'list.delete':      ['Delete', 'Удалить', 'מחק'],
  'list.create':      ['Create a game', 'Создать игру', 'צור משחק'],
  'list.open':        ['Open game', 'Открыть игру', 'פתח משחק'],
  'list.finished':    ['Finished', 'Завершена', 'הסתיים'],
  'list.vs':          [' vs ', ' против ', ' נגד '],
  'list.ai':          ['AI', 'ИИ', 'בוט'],
  'list.openSeat':    ['open', 'свободно', 'פנוי'],
  'list.delAllTitle': ['Delete all games', 'Удалить все игры', 'מחיקת כל המשחקים'],
  'list.delAllMsg':   ['Delete all {0} games on the server? This can\'t be undone.', 'Удалить все игры на сервере ({0})? Это нельзя отменить.', 'למחוק את כל {0} המשחקים שבשרת? אי אפשר לבטל את זה.'],
  'list.delAllOk':    ['Delete all {0}', 'Удалить все {0}', 'מחק את כל {0}'],
  'list.delTitle':    ['Delete game', 'Удалить игру', 'מחיקת משחק'],
  'list.delMsg':      ['Delete "{0}"? This can\'t be undone.', 'Удалить «{0}»? Это нельзя отменить.', 'למחוק את "{0}"? אי אפשר לבטל את זה.'],
  'cancel':           ['Cancel', 'Отмена', 'ביטול'],

  'status.CREATED':   ['CREATED', 'НОВАЯ', 'חדש'],
  'status.SETUP':     ['SETUP', 'ПОДГОТОВКА', 'הכנה'],
  'status.PLAY':      ['PLAY', 'ИДЁТ', 'במשחק'],
  'status.ENDED':     ['ENDED', 'ЗАВЕРШЕНА', 'הסתיים'],

  'voice.join':       ['Join voice', 'Войти в голосовой чат', 'הצטרף לשיחה'],
  'voice.you':        ['You', 'Вы', 'אתה'],
  'voice.mute':       ['Mute', 'Выкл. микрофон', 'השתק'],
  'voice.unmute':     ['Unmute', 'Вкл. микрофон', 'בטל השתקה'],
  'voice.cc':         ['Live captions', 'Субтитры', 'כתוביות'],
  'voice.leave':      ['Leave', 'Выйти', 'עזוב'],
};

@Injectable({providedIn: 'root'})
export class I18nService {
  private static readonly KEY = 'lang';

  constructor(private general: GeneralService, private dal: DALService) {}

  /** The signed-in user's language; before login, the one last used in this browser. */
  get lang(): Lang {
    const l = this.general.User?.lang || this.saved();
    return l === 'ru' || l === 'he' ? l : 'en';
  }
  get dir(): 'ltr' | 'rtl' { return this.lang === 'he' ? 'rtl' : 'ltr'; }

  private saved(): string {
    try { return localStorage.getItem(I18nService.KEY) || ''; } catch { return ''; }
  }

  /** Make the page follow the current language. Call after login and after a change. */
  apply() {
    try { localStorage.setItem(I18nService.KEY, this.lang); } catch { /* storage blocked */ }
    document.documentElement.lang = this.lang;
    document.documentElement.dir = this.dir;
  }

  /** The user picked a language: tell the server, then `done` (refetch whatever shows texts). */
  set(lang: Lang, done?: () => void) {
    if (this.general.User) this.general.User.lang = lang;
    try { localStorage.setItem('user', JSON.stringify(this.general.User)); } catch { /* storage blocked */ }
    this.apply();
    this.dal.setLang(lang).subscribe(() => done?.());
  }

  /** One text of the client's own screens. `lang` overrides the user's (3D views pass 'en'). */
  t(key: string, args: any[] = [], lang?: string): string {
    const row = TEXTS[key];
    if (!row) return key;
    const l = lang || this.lang;
    let s = row[l === 'ru' ? 1 : l === 'he' ? 2 : 0];
    args.forEach((a, i) => s = s.split('{' + i + '}').join(String(a)));
    return s;
  }
}

// {{ 'list.create' | t }}   {{ 'list.hello' | t:user.name }}
// Impure on purpose: the language can change while the view stays mounted.
@Pipe({name: 't', pure: false, standalone: false})
export class TPipe implements PipeTransform {
  constructor(private i18n: I18nService) {}
  transform(key: string, ...args: any[]): string { return this.i18n.t(key, args); }
}
