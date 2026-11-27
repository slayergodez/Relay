using System.Windows;
using System.Windows.Media;

namespace Relay;

internal static class Appearance
{
    public static SolidColorBrush Brush(string value)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        b.Freeze();
        return b;
    }
    public static void Apply(Preferences s)
    {
        var r = Application.Current.Resources;
        string[] keys = ["Canvas", "Surface", "Ink", "Muted", "Line", "Soft", "Accent", "Selection", "Hero", "Mint"];
        bool light = s.ColorMode == "Light";
        var accent = s.AccentColor switch
        {
            "Green" => "#176B48",
            "Purple" => "#7040B6",
            "Orange" => "#FF4F00",
            _ => "#002FA7"
        };
        var darkAccent = s.AccentColor switch
        {
            "Green" => "#86D6AC",
            "Purple" => "#C8AEFF",
            "Orange" => "#FFB380",
            _ => "#8CAFFF"
        };
        string[] colors = light
            ? ["#FFFFFF", "#F7F7F8", "#18181B", "#66666E", "#E1E1E5", "#F0F0F2",
                accent, "#EBEDF5", "#F7F7F8", accent]
            : ["#18181B", "#202024", "#F7F7F8", "#A4A4AD", "#39393F", "#29292F",
                darkAccent, "#303036", "#202024", darkAccent];
        for (int i = 0; i < colors.Length; i++) r[keys[i]] = Brush(colors[i]);
        r["UiFont"] = new FontFamily("Helvetica Neue, Arial");
        r["ButtonRadius"] = new CornerRadius(3);
        r["CardRadius"] = new CornerRadius(0);
        bool ru = s.Language != "en";
        foreach (var (key, a, b) in Words) r["Tr." + key] = ru ? a : b;
    }
    public static string T(string key) => (string)Application.Current.FindResource("Tr." + key);
    private static readonly (string, string, string)[] Words =
    [
        ("Home","Главная","Home"), ("Settings","Настройки","Settings"),
        ("Advanced","Расширенные","Advanced"),
        ("AdvLocalActive","Локальный профиль активен","Local profile active"),
        ("AdvServiceActive","Служба запущена","Service running"),
        ("AdvServiceStopped","Служба остановлена","Service stopped"),
        ("AdvServiceTransition","Служба меняет состояние","Service changing state"),
        ("AdvServiceOwnProfile","Используется профиль службы","Using the service profile"),
        ("AdvManageService","Управление службой","Manage service"),
        ("AdvStartLocal","Запустить локально","Run locally"),
        ("AdvStopLocalAction","Остановить локальный профиль","Stop local profile"),
        ("AdvService","Служба Windows","Windows service"),
        ("AdvServiceHint","Служба запускает выбранный профиль при загрузке Windows. Чтобы обновить её профиль или списки, переустановите службу.","The service starts the selected profile at boot. Reinstall it to apply changes to its profile or lists."),
        ("AdvInstall","Установить службу","Install service"), ("AdvRemove","Удалить службу","Remove service"),
        ("AdvStart","Запустить службу","Start service"), ("AdvStop","Остановить службу","Stop service"),
        ("AdvRefresh","Обновить статус","Refresh status"), ("AdvNotInstalled","Служба не установлена","Service not installed"),
        ("AdvServiceRunning","Перед локальным запуском остановите службу Relay во вкладке «Расширенные».","Stop the Relay service on the Advanced tab before running a local profile."),
        ("AdvFilters","Фильтры","Filters"), ("AdvGame","Game Filter для выбранного профиля","Game Filter for the selected profile"),
        ("AdvSelectFlowseal","Выберите на главной профиль Flowseal.","Select a Flowseal profile on the Home tab."),
        ("AdvStopLocal","Остановите локальный движок, чтобы изменить фильтр.","Stop the local engine to change this filter."),
        ("AdvIpSet","IPSet Filter","IPSet Filter"), ("AdvIpNone","Выключен","Off"), ("AdvIpLoaded","По списку","Use list"), ("AdvIpAny","Все IP","All IPs"),
        ("AdvIpUpdate","Обновить список IP","Update IP list"), ("AdvDone","Готово","Done"),
        ("AdvDiagnostic","Диагностика","Diagnostics"), ("AdvRunChecks","Запустить диагностику","Run diagnostics"),
        ("AdvDiscordCache","Очистить кэш Discord","Clear Discord cache"), ("AdvSteamCache","Очистить веб-кэш Steam","Clear Steam web cache"),
        ("AdvCacheConfirm","Закройте {0} и подтвердите очистку его кэша.","Exit {0} and confirm cache cleanup."),
        ("AdvCacheEmpty","Кэш {0} не найден.","No {0} cache found."), ("AdvCacheDone","Кэш {0} очищен.","Cleared {0} cache."),
        ("AdvFilesOk","Файлы движка проверены.","Engine files verified."),
        ("AdvDriverMissing","Служба драйвера WinDivert не зарегистрирована.","No registered WinDivert driver service found."),
        ("AdvWinwsRunning","Обнаружен отдельный процесс winws.exe.","A standalone winws.exe process is running."),
        ("AdvWinwsClear","Отдельных процессов winws.exe нет.","No standalone winws.exe process found."),
        ("Themes","Темы","Themes"), ("ColorMode","Стиль","Style"), ("AccentColor","Акцентный цвет","Accent color"),
        ("BaseTheme","Основная","Default"),
        ("Dark","Тёмная","Dark"), ("Light","Светлая","Light"),
        ("Blue","Синий","Blue"), ("Green","Зелёный","Green"),
        ("Purple","Фиолетовый","Purple"), ("Orange","Оранжевый","Orange"),
        ("TgProxy","Локальный MTProto-прокси","Local MTProto proxy"),
        ("TgStart","Запустить прокси","Start proxy"), ("TgStop","Остановить прокси","Stop proxy"),
        ("TgConnect","Подключение Telegram","Connect Telegram"), ("TgOpen","Открыть в Telegram","Open in Telegram"),
        ("TgCopy","Скопировать ссылку","Copy link"), ("TgCopied","Ссылка скопирована","Link copied"),
        ("TgManual","Для ручной настройки выберите MTProto в Telegram и укажите адрес, порт и ключ из этой вкладки.","For manual setup, select MTProto in Telegram and use the address, port and key from this tab."),
        ("TgSecret","Ключ MTProto","MTProto key"), ("TgNewKey","Новый ключ","New key"),
        ("TgConfirmKey","Создать новый ключ? В Telegram потребуется обновить настройки прокси.","Generate a new key? You'll need to update the proxy settings in Telegram."),
        ("TgPort","Локальный порт","Local port"), ("TgFallback","Разрешить прямой TCP, если WebSocket недоступен","Allow direct TCP if WebSocket is unavailable"),
        ("StartupProxyHint","При включённой автозагрузке прокси Telegram запускается вместе с Relay.","When Windows startup is enabled, the Telegram proxy starts with Relay."),
        ("TgSessions","Подключения за сессию","Connections this session"), ("TgActive","Активные","Active"),
        ("TgErrors","Ошибки","Errors"), ("TgPortBusy","Порт недоступен. Выберите другой.","Port unavailable. Choose another port."),
        ("TgInvalidPort","Введите номер порта от 1 до 65535.","Enter a port from 1 to 65535."),
        ("TgClipboardError","Буфер обмена недоступен.","Clipboard unavailable."),
        ("TgOpenError","Windows не смогла открыть ссылку. Скопируйте её или настройте прокси вручную.","Windows couldn't open the link. Copy it or configure the proxy manually."),
        ("Engine","Сетевой движок","Network engine"), ("Stopped","Остановлен","Stopped"), ("Running","Активен","Running"),
        ("Starting","Подключение…","Connecting…"), ("Stopping","Остановка…","Stopping…"),
        ("Profile","Профиль","Profile"),
        ("Profiles","Профили","Profiles"), ("Check","Проверить сайты","Check sites"), ("Log","Журнал","Activity log"),
        ("CheckAll","Проверить все профили","Check all profiles"), ("CancelBatch","Отменить проверку","Cancel checks"),
        ("BatchProgress","Проверка {0} из {1} · {2}","Checking {0} of {1} · {2}"), ("BatchStopping","Отмена проверки…","Cancelling checks…"),
        ("BatchDone","Проверка всех профилей завершена","All profile checks finished"), ("BatchCancelled","Проверка профилей отменена","Profile checks cancelled"),
        ("Clear","Очистить","Clear"), ("Empty","Пока нет событий","No events yet"), ("Ready","Приложение готово","Application ready"),
        ("Picked","Выбран профиль","Selected profile"), ("Started","Движок запущен","Engine started"), ("Ended","Движок остановлен","Engine stopped"),
        ("NoProfiles","Добавьте файл .cfg в папку configs","Add a .cfg file to the configs folder"),
        ("Idle","Нет замера","No result"), ("Checking","Проверяется","Checking"), ("Online","Доступен","Reachable"),
        ("Slow","Медленный ответ","Slow response"), ("Limited","Ответ ограничен","Limited response"), ("Offline","Недоступен","Unreachable"),
        ("CheckDone","Проверка завершена","Check finished"), ("CheckHint","Запустите профиль для проверки сайтов","Start a profile to check sites"),
        ("Design","Оформление","Appearance"),
        ("Language","Язык","Language"), ("Behavior","Работа приложения","Application behavior"),
        ("TraySetting","Сворачивать в трей при закрытии окна","Keep running in tray when the window closes"),
        ("StartupEnable","Включить запуск с Windows","Start Relay with Windows"),
        ("StartupDisable","Отключить запуск с Windows","Stop launching with Windows"),
        ("CheckMode","Проверка сайтов","Site checks"),
        ("CheckDefault","По умолчанию · 2 мин","Default · 2 min"),
        ("CheckOnce","Один раз при запуске","Once on startup"),
        ("CheckCustom","Свой интервал","Custom interval"),
        ("CheckMinutes","{0} мин","{0} min"),
        ("Updates","Обновления","Updates"), ("Feed","Источник обновлений","Update source"),
        ("FeedHint","HTTPS-адрес или путь к файлу release.json","HTTPS URL or path to release.json"),
        ("Browse","Обзор…","Browse…"), ("Update","Проверить обновления","Check for updates"), ("Searching","Проверка…","Checking…"),
        ("ChooseFeed","Выберите release.json из папки релиза или укажите HTTPS-адрес.","Choose release.json from a release folder or enter its HTTPS URL."),
        ("Latest","Установлена актуальная версия","You have the latest version"),
        ("Available","Установить версию {0}? Приложение закроется для обновления.","Install version {0}? The app will close for the update."),
        ("Downloading","Подготовка обновления…","Preparing update…"), ("Error","Ошибка","Error"),
        ("Show","Открыть Relay","Open Relay"), ("Quit","Завершить работу","Quit Relay"),
        ("Cancelled","Запуск отменён в окне Windows","Start cancelled in the Windows prompt"),
        ("SaveError","Не удалось сохранить настройки","Could not save settings"),
        ("LastCheck","Последняя проверка","Last check"), ("Selected","Выбран","Selected"),
        ("Pending","Операция выполняется","Working"), ("Folder","Открыть папку профилей","Open profiles folder"),
        ("Reload","Перечитать профили","Reload profiles"), ("ResetView","Восстановить окно","Restore window"),
        ("MinimizeWindow","Свернуть","Minimize"), ("MaximizeWindow","Развернуть","Maximize"), ("CloseWindow","Закрыть","Close"),
        ("Version","Версия","Version"), ("Portable","Портативная версия","Portable edition"), ("Installed","Установленная версия","Installed edition")
    ];
}
