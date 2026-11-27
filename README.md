# Relay

<p>
  <img src="src/Relay/Assets/relay-mark.svg" alt="Relay" width="28" align="left">
  <strong>Relay</strong> — настольное приложение для Windows 10 и 11 (x64) для настройки, проверки и запуска сетевых профилей на базе <code>winws</code>. Является модифицированным форком проекта <a href="https://github.com/Flowseal/zapret-discord-youtube">Flowseal/zapret-discord-youtube</a> (на основе релиза <code>1.10.4</code>) с графическим интерфейсом на WPF, службой Windows и встроенным локальным MTProto-прокси для Telegram Desktop.
</p>

## Возможности

- **Профили и стратегии Flowseal** — 22 стратегии из [Flowseal 1.10.4](https://github.com/Flowseal/zapret-discord-youtube/releases/tag/1.10.4) (`General (Original)`, `ALT`, `ALT2–ALT13`, `EXP`, `FAKE TLS AUTO`, `SIMPLE FAKE`) и 3 стартовых профиля Relay (`General.cfg`, `Alternate.cfg`, `Simple.cfg`), поддержка пользовательских `.cfg`-профилей и списков доменов/IP.
- **Проверка доступности сайтов** — параллельная проверка конечных точек Discord, YouTube и X для активного профиля, настраиваемый интервал проверок и последовательный перебор всех профилей одной кнопкой.
- **Локальный режим и служба Windows** — запуск в пользовательской сессии (с треем и восстановлением состояния) или установка автономной службы `RelayDesktopEngine`, работающей с загрузки Windows.
- **Встроенный MTProto-прокси для Telegram** — локальный прокси (`127.0.0.1:1443`) с маршрутизацией в дата-центры Telegram через WebSocket поверх TLS и опциональным TCP fallback, основанный на протоколе [Flowseal/tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy/tree/9f71904e1a4a282fd9e5044bbb71d59f4d30576b).
- **Расширенные инструменты** — независимая настройка Game Filter (TCP/UDP) для профилей Flowseal, переключение и обновление IPSet Filter, проверка SHA-256 файлов движка и диагностика WinDivert/winws, очистка кэша Discord и веб-кэша Steam.
- **Интерфейс и обновления** — светлая и тёмная темы, четыре акцентных цвета, русский и английский языки, автообновление по `release.json` (ZIP и MSI с проверкой SHA-256).

## Скриншоты

| Главная (светлая тема) | Главная (тёмная тема) |
| --- | --- |
| ![Главная — светлая тема](docs/screenshots/home-light.png) | ![Главная — тёмная тема](docs/screenshots/home-dark.png) |

| Расширенные | Настройки |
| --- | --- |
| ![Расширенные](docs/screenshots/advanced-light.png) | ![Настройки](docs/screenshots/settings-light.png) |

## Установка и запуск

Собранные дистрибутивы (с включённой средой .NET) можно получить на странице **Releases** либо собрать локально из исходного кода с помощью `build.ps1`.

- **Portable (`Relay-<version>-win-x64-portable.zip`)** — распакуйте архив в доступную для записи папку и запустите `Relay.exe`. Каталоги `engine` и `configs` должны находиться рядом с исполняемым файлом; настройки сохраняются в `data/settings.json`.
- **Setup (`Relay-<version>-win-x64-setup.msi`)** — установщик WiX для текущего пользователя (по умолчанию `%LOCALAPPDATA%\Programs\Relay`, с возможностью выбора папки и ярлыком в меню «Пуск»). Настройки сохраняются в `%LOCALAPPDATA%\RelayDesktop\data`.

### Локальный запуск и служба Windows

| Режим | Используемый профиль | Когда работает |
| --- | --- | --- |
| **Запустить локально** | Выбранный на вкладке «Главная». | Пока запущен Relay (в том числе в трее). |
| **Служба Windows** | Снимок профиля и списков на момент установки службы. | С загрузки Windows, даже после выхода из Relay. |

Чтобы установить службу, остановите локальный движок, выберите нужный профиль на главной странице и нажмите **Расширенные → Установить службу**. Перед ручным запуском или пакетной проверкой профилей службу необходимо остановить.

### Прокси Telegram

1. Откройте вкладку **Telegram** и нажмите **Запустить прокси**.
2. Нажмите **Открыть в Telegram** или настройте MTProto вручную (`127.0.0.1`, порт и ключ со вкладки).
3. Если включён параметр **Запуск с Windows** в настройках, прокси запускается автоматически вместе с приложением.

## Профили и проверка сайтов

JSON-конфигурации хранятся в [configs](configs/). Пользовательские списки доменов и IP находятся в [configs/lists](configs/lists/) (`list-general-user.txt`, `list-exclude-user.txt`, `ipset-exclude-user.txt`, `ipset-all.txt`).

<details>
<summary>Параметры пользовательских профилей Relay и стратегий Flowseal</summary>

| Поле | Назначение |
| --- | --- |
| `strategy` | `multisplit`, `fakedsplit`, `fake` или `flowseal`. |
| `domains` | Список доменов для правил HTTP, TLS и QUIC (для стратегий Relay). |
| `repeats` | Число повторов (`1..20`). |
| `splitPosition` | Позиция разделения TCP (`1..100`). |
| `voice` | Правило Discord/STUN для голосовых UDP-портов. |
| `flowseal.gameTcp`, `flowseal.gameUdp` | Игровые порты/диапазоны (`12` по умолчанию — фильтр выключен). |
| `descriptionRu`, `descriptionEn` | Локализованные подписи профиля. |

Для стратегий Flowseal допустимые аргументы командной строки ограничены белым списком [Flowseal.options](src/Relay/Flowseal.options).

</details>

Проверка сайтов открывает три прямых HTTPS-соединения без использования прокси: Discord (`discord.com/api/v10/gateway`), YouTube (`www.youtube.com/generate_204`) и X (`x.com/robots.txt`).

## Сборка из исходного кода

Требования: Windows x64, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) и доступ к NuGet для восстановления зависимостей (`System.ServiceProcess.ServiceController` и `WixToolset.Sdk` / `WixToolset.UI.wixext`).

### Сборка решения и дистрибутивов

```powershell
# Сборка решения (приложение и smoke-тесты)
dotnet build Relay.sln -c Release

# Сборка автономного Portable ZIP, установщика MSI и release.json в папку builds/
.\build.ps1
```

Версия задаётся в [Directory.Build.props](Directory.Build.props) или параметром `-Version`. Для встраивания HTTPS-источника обновлений передайте `-UpdateFeed`:

```powershell
.\build.ps1 -Version 0.4.12 -UpdateFeed 'https://example.com/relay/release.json'
```

### Автоматические проверки

Проект [tests/Smoke](tests/Smoke/) проверяет профили Flowseal 1.10.4, целостность сборок ZIP/MSI, обновление и откат portable-версии, IPC пакетной проверки и локальный MTProto-прокси:

```powershell
# Локальные тесты MTProto-прокси (WebSocket и TCP)
dotnet run --project tests/Smoke -c Release -- --telegram

# Проверка собранных артефактов release.json (добавьте --dry-run для проверки аргументов через Relay.exe)
dotnet run --project tests/Smoke -c Release -- builds/release.json

# Проверка SHA-256 файлов движка, аргументов и именованного канала Relay.exe
dotnet run --project tests/Smoke -c Release -- --engine-only
```

Дополнительные ключи: `--telegram-live` (проверка MTProto с DC2 Telegram), `--network` (живые HTTPS-проверки сайтов), `--live-engine` (живой запуск с UAC).

### Пересборка нативного движка

Интерфейс запускает нативный модуль `engine/Relay.exe` (ядро `winws` на C с мостом именованного канала из [native/relay-engine](native/relay-engine/)). Для обычной сборки ZIP/MSI используется готовый бинарный файл, контрольная сумма которого проверяется через [engine.sha256](src/Relay/engine.sha256). При пересборке с помощью Cygwin (`gcc`, `binutils`, `zlib-devel`, Win32 headers) и исходников [bol-van/zapret](https://github.com/bol-van/zapret/tree/c849e55ef0f1c244206f5a05ff7b1ab41a3824ee) обновите хэш `Relay.exe` в `src/Relay/engine.sha256`.

### Импорт профилей Flowseal

Для воспроизведения импорта стратегий и списков из локальной копии Flowseal `1.10.4`:

```powershell
node tools/import-flowseal.mjs <путь-к-копии-Flowseal-1.10.4>
```

## Структура репозитория

```text
Relay/
├── configs/                # Профили (.cfg) и пользовательские списки (configs/lists/)
├── docs/screenshots/       # Скриншоты интерфейса
├── engine/                 # Нативный Relay.exe, WinDivert, cygwin1.dll, списки и .bin образцы
├── licenses/               # Тексты лицензий и перечень компонентов (Sources.txt)
├── native/relay-engine/    # IPC-адаптация winws и скрипт нативной сборки
├── packaging/              # WiX-проект и манифест MSI-установщика
├── src/Relay/              # Исходный код WPF-приложения и MTProto-прокси
├── tests/Smoke/            # Smoke-тесты профилей, обновлений, IPC и MTProto
├── tools/                  # Скрипт импорта стратегий из Flowseal
├── build.ps1               # Скрипт публикации Portable ZIP, MSI и release.json
├── Directory.Build.props   # Общие свойства и версия сборки
├── LICENSE                 # Лицензия MIT и уведомления об авторстве
└── Relay.sln               # Решение Visual Studio / MSBuild
```

## Лицензии и авторство

Relay основан на проектах и компонентах:

- **[Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube)** — стратегии, списки, пакетные образцы и бинарное окружение ([Flowseal.txt](licenses/Flowseal.txt), MIT).
- **[Flowseal/tg-ws-proxy](https://github.com/Flowseal/tg-ws-proxy)** — архитектура и протокол маршрутизации MTProto через WebSocket ([TgWsProxy.txt](licenses/TgWsProxy.txt), MIT).
- **[bol-van/zapret](https://github.com/bol-van/zapret)** (`winws`) — ядро обработки пакетов (MIT).
- **[basil00/WinDivert](https://github.com/basil00/WinDivert)** — драйвер перехвата трафика ([WinDivert.txt](licenses/WinDivert.txt), LGPLv3 / GPLv2).
- **Cygwin 3.4.10**, **zlib 1.4**, **.NET / WPF** — уведомления и полные тексты лицензий находятся в [licenses/Sources.txt](licenses/Sources.txt).

> [!NOTE]
> WinDivert использует драйвер перехвата пакетов Windows и может вызывать ложные срабатывания антивирусов. Контрольные суммы всех файлов в `engine/` зафиксированы в [src/Relay/engine.sha256](src/Relay/engine.sha256) и проверяются перед каждым запуском.
