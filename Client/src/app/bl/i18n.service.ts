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

  'lb.practice':      ['Practice with bots', 'Тренировка с ботами', 'תרגול מול בוטים'],
  'lb.practiceSub':   ['Learn by playing: bots take the other seats, and the game tells you at every step what to do.', 'Учитесь играя: боты займут остальные места, а игра на каждом шаге подскажет, что делать.', 'לומדים תוך כדי משחק: בוטים יושבים בשאר המקומות, והמשחק אומר בכל שלב מה לעשות.'],
  'tv.this':          ['This screen is a TV', 'Этот экран - телевизор', 'המסך הזה הוא טלוויזיה'],
  'tv.wait':          ['On a phone, open a table and choose “Add a TV” in its waiting room: the table appears here.', 'На телефоне откройте стол и в комнате ожидания выберите «Добавить ТВ»: стол появится здесь.', 'בטלפון, פתחו שולחן ובחרו בחדר ההמתנה "הוסף טלוויזיה": השולחן יופיע כאן.'],
  'tv.add':           ['Add a TV', 'Добавить ТВ', 'הוסף טלוויזיה'],
  'tv.how':           ['The table appears on the TV and follows the game. A screen becomes a TV with “Use this screen as a TV” on the login page.', 'Стол появится на ТВ и будет следовать за игрой. Экран становится ТВ кнопкой «Использовать этот экран как телевизор» на странице входа.', 'השולחן יופיע בטלוויזיה וילווה את המשחק. מסך נהיה טלוויזיה דרך "השתמש במסך הזה כטלוויזיה" בדף הכניסה.'],
  'tv.none':          ['No TV is on now.', 'Сейчас нет включённых ТВ.', 'אין כרגע טלוויזיה פעילה.'],
  'tv.show':          ['Show', 'Показать', 'הצג'],
  'tv.shown':         ['Showing · stop', 'Показывает · убрать', 'מוצג · הסר'],
  'home.tv':          ['Use this screen as a TV', 'Использовать этот экран как телевизор', 'השתמש במסך הזה כטלוויזיה'],
  'alert.turn':       ['Your turn', 'Ваш ход', 'תורך'],
  'alert.body':       ['It is your turn in MG X.', 'В MG X ваш ход.', 'ב-MG X תורך לשחק.'],
  'alert.on':         ['Turn alerts: on. A sound and a notification when it is your turn and you are elsewhere.', 'Оповещения о ходе включены: звук и уведомление, когда ваш ход, а вы в другом окне.', 'התראות תור פעילות: צליל והתראה כשתורך ואתה במקום אחר.'],
  'alert.off':        ['Turn alerts: off', 'Оповещения о ходе выключены', 'התראות תור כבויות'],
  'list.signout':     ['Sign out', 'Выйти', 'יציאה'],
  'list.delDone':    ['Delete finished', 'Удалить завершённые', 'מחק משחקים שנגמרו'],
  'list.delete':      ['Delete', 'Удалить', 'מחק'],
  'list.finished':    ['Finished', 'Завершена', 'הסתיים'],
  'list.ai':          ['AI', 'ИИ', 'בוט'],
  'list.delDoneTitle': ['Delete finished games', 'Удалить завершённые игры', 'מחיקת משחקים שנגמרו'],
  'list.delDoneMsg': ['Delete all {0} finished games? This can\'t be undone.', 'Удалить все завершённые игры ({0})? Это нельзя отменить.', 'למחוק את כל {0} המשחקים שנגמרו? אי אפשר לבטל את זה.'],
  'list.delDoneOk':  ['Delete {0}', 'Удалить {0}', 'מחק {0}'],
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

  'room.wait':        ['Waiting room', 'Комната ожидания', 'חדר המתנה'],
  'room.on':          ['In play', 'Идёт игра', 'המשחק בעיצומו'],
  'room.toList':      ['Games list', 'Список игр', 'רשימת המשחקים'],
  'room.taken':       ['{0} of {1} seats taken', 'Занято мест: {0} из {1}', '{0} מתוך {1} מקומות תפוסים'],
  'room.need':        ['{0} needed to start', 'для начала нужно {0}', 'צריך {0} כדי להתחיל'],
  'room.ready':       ['ready to start', 'можно начинать', 'אפשר להתחיל'],
  'room.playing':     ['The game is on. Open it to play or to watch.', 'Игра идёт. Откройте её, чтобы играть или смотреть.', 'המשחק בעיצומו. פתחו אותו כדי לשחק או לצפות.'],
  'room.finished':    ['This game has finished.', 'Эта игра завершена.', 'המשחק הזה הסתיים.'],
  'room.open':        ['Open seat', 'Свободное место', 'מקום פנוי'],
  'room.you':         ['you', 'вы', 'אתה'],
  'room.bot':         ['Bot', 'Бот', 'בוט'],
  'room.sit':         ['Sit here', 'Сесть', 'לשבת כאן'],
  'room.leave':       ['Free the seat', 'Освободить место', 'לפנות את המקום'],
  'room.inviteWatch': ['Invite to watch', 'Пригласить смотреть', 'הזמינו לצפות'],
  'room.settings':    ['Settings', 'Настройки', 'הגדרות'],
  'room.heads':       ['Show player avatars', 'Показывать аватары игроков', 'להציג את דמויות השחקנים'],
  'room.headsSub':    ["Everyone's head at the table", 'Голова каждого за столом', 'הראש של כל אחד ליד השולחן'],
  'room.voice':       ['Voice chat', 'Голосовой чат', 'שיחה קולית'],
  'room.voiceSub':    ['Talk while you play', 'Разговаривайте во время игры', 'לדבר תוך כדי משחק'],
  'room.spect':       ['Spectators may talk too', 'Зрители тоже могут говорить', 'גם צופים יכולים לדבר'],
  'room.spectSub':    ['Otherwise only the players', 'Иначе только игроки', 'אחרת רק השחקנים'],
  'room.cardBack':    ['Card back', 'Рубашка карт', 'גב הקלפים'],
  'room.start':       ['Start the game', 'Начать игру', 'התחילו את המשחק'],
  'room.more':        ['{0} more to start', 'Нужно ещё: {0}', 'חסרים עוד {0}'],
  'room.openGame':    ['Open the game', 'Открыть игру', 'פתחו את המשחק'],
  'room.restart':     ['Restart', 'Начать заново', 'התחלה מחדש'],
  'room.waitHost':    ['{0} is the host: only the host adds bots and starts the game.', '{0} — ведущий: только ведущий добавляет ботов и начинает игру.', '{0} הוא המארח: רק המארח מוסיף בוטים ומתחיל את המשחק.'],
  'room.waitHost0':   ['Waiting for the host to start the game.', 'Ждём, пока ведущий начнёт игру.', 'ממתינים שהמארח יתחיל את המשחק.'],
  'room.dm':          ['Dungeon Master', 'Мастер', 'שליט המבוך'],
  'room.seat':        ['Seat {0}', 'Место {0}', 'מקום {0}'],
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
