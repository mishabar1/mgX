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
export const LANGS: {code: Lang, label: string, short: string}[] = [
  {code: 'en', label: 'English', short: 'EN'},
  {code: 'ru', label: 'Русский', short: 'РУС'},
  {code: 'he', label: 'עברית', short: 'עב'},
];

// key -> [en, ru, he]. {0}, {1} are filled from the arguments.
const TEXTS: {[key: string]: [string, string, string]} = {
  'home.tagline':     ['Board games with friends: on the phone, on the computer, in VR.', 'Настольные игры с друзьями: на телефоне, на компьютере, в VR.', 'משחקי קופסה עם חברים: בטלפון, במחשב וב־VR.'],
  'home.who':         ['Your name', 'Ваше имя', 'השם שלך'],
  'home.name':        ['How the others will see you', 'Так вас увидят другие', 'כך האחרים יראו אותך'],
  'home.login':       ['Enter', 'Войти', 'כניסה'],
  'home.error':       ['Could not sign in. Is the server running?', 'Не удалось войти. Сервер запущен?', 'הכניסה נכשלה. האם השרת פועל?'],

  'list.signout':     ['Sign out', 'Выйти', 'יציאה'],
  'list.deleteAll':   ['Delete all', 'Удалить все', 'מחק הכול'],
  'list.delete':      ['Delete', 'Удалить', 'מחק'],
  'list.finished':    ['Finished', 'Завершена', 'הסתיים'],
  'list.ai':          ['AI', 'ИИ', 'בוט'],
  'list.delAllTitle': ['Delete all games', 'Удалить все игры', 'מחיקת כל המשחקים'],
  'list.delAllMsg':   ['Delete all {0} games on the server? This can\'t be undone.', 'Удалить все игры на сервере ({0})? Это нельзя отменить.', 'למחוק את כל {0} המשחקים שבשרת? אי אפשר לבטל את זה.'],
  'list.delAllOk':    ['Delete all {0}', 'Удалить все {0}', 'מחק את כל {0}'],
  'list.delTitle':    ['Delete game', 'Удалить игру', 'מחיקת משחק'],
  'list.delMsg':      ['Delete "{0}"? This can\'t be undone.', 'Удалить «{0}»? Это нельзя отменить.', 'למחוק את "{0}"? אי אפשר לבטל את זה.'],
  'cancel':           ['Cancel', 'Отмена', 'ביטול'],

  'lb.yours':         ['Your games', 'Ваши игры', 'המשחקים שלך'],
  'lb.openTables':    ['Open tables: join in', 'Открытые столы: присоединяйтесь', 'שולחנות פתוחים: הצטרפו'],
  'lb.live':          ['Playing now', 'Сейчас играют', 'משחקים עכשיו'],
  'lb.done':          ['Finished · {0}', 'Завершённые · {0}', 'הסתיימו · {0}'],
  'lb.new':           ['New game', 'Новая игра', 'משחק חדש'],
  'lb.noGames':       ['No games of yours yet. Pick a game below and open a table.', 'У вас пока нет игр. Выберите игру ниже и откройте стол.', 'עדיין אין לך משחקים. בחרו משחק למטה ופתחו שולחן.'],
  'lb.waiting':       ['Waiting for players · {0} of {1}', 'Ждём игроков · {0} из {1}', 'ממתינים לשחקנים · {0} מתוך {1}'],
  'lb.ready':         ['Ready to start · {0} at the table', 'Можно начинать · за столом {0}', 'מוכן להתחלה · {0} ליד השולחן'],
  'lb.playing':       ['In play', 'Идёт игра', 'המשחק בעיצומו'],
  'lb.goOpen':        ['Open', 'Открыть', 'פתח'],
  'lb.goJoin':        ['Join', 'Войти', 'הצטרף'],
  'lb.goWatch':       ['Watch', 'Смотреть', 'צפה'],
  'lb.goContinue':    ['Continue', 'Продолжить', 'המשך'],
  'lb.goResult':      ['Result', 'Итог', 'תוצאה'],
  'lb.players':       ['{0} players', 'Игроков: {0}', '{0} שחקנים'],
  'lb.mode2d':        ['On the phone · English, Русский, עברית', 'На телефоне · English, Русский, עברית', 'בטלפון · English, Русский, עברית'],
  'lb.mode3d':        ['3D · also in VR · English', '3D · также в VR · на английском', 'תלת־ממד · גם ב־VR · באנגלית'],
  'lb.createTable':   ['Open a table', 'Открыть стол', 'פתחו שולחן'],

  'inv.title':        ['Invite friends', 'Пригласить друзей', 'הזמינו חברים'],
  'inv.scan':         ['Point a phone camera at the code, or send the link.', 'Наведите камеру телефона на код или отправьте ссылку.', 'כוונו מצלמת טלפון אל הקוד, או שלחו את הקישור.'],
  'inv.copy':         ['Copy link', 'Скопировать', 'העתק קישור'],
  'inv.copied':       ['Copied', 'Скопировано', 'הועתק'],
  'inv.share':        ['Send', 'Отправить', 'שליחה'],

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

  /** A language was picked: kept in this browser, and on the server once somebody is signed in;
   *  then `done` (refetch whatever shows texts). */
  set(lang: Lang, done?: () => void) {
    try { localStorage.setItem(I18nService.KEY, lang); } catch { /* storage blocked */ }
    if (!this.general.User) { this.apply(); done?.(); return; }
    this.general.User.lang = lang;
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

// {{ 'lb.new' | t }}   {{ 'lb.done' | t:done.length }}
// Impure on purpose: the language can change while the view stays mounted.
@Pipe({name: 't', pure: false, standalone: false})
export class TPipe implements PipeTransform {
  constructor(private i18n: I18nService) {}
  transform(key: string, ...args: any[]): string { return this.i18n.t(key, args); }
}
