# SiaDeskClient — архитектура (MVVM)

> **Актуальность.** Разделы о локальной оболочке `Ui/StandardWindow`, `Ui/SiaBlankStyles`, локальных `themes/` и собственной шапке — исторический срез до миграции. Действующая оболочка с 0.1.449–0.1.452: `SiaGlobe.UI.Kit` (`SiaShellWindow`/`SiaFrameWindow`/`SiaSettingsWindow`/`SiaSectionsSettingsWindow`), встроенный `ui.manifest.json`, актуальные детали — в [README.md](README.md).

> Актуальная UI-архитектура: `README.md` (SiaGlobe.UI.Kit, `ui.manifest.json`, `SiaShellWindow`/`SiaFrameWindow`, `SiaSettingsWindow`/`SiaSectionsSettingsWindow`, `SiaThemeCard.IsSelected`, `SiaUiRuntime`). Разделы ниже с прежними локальными оболочками оставлены как исторический контекст предметной логики.

**Действующее с 0.1.461 (28.12.2026):** главное окно — `SiaShellWindow`; вспомогательные формы (`ConnectionForm`, `NetworkScannerWindow`, `SessionWindow`, диалоги) — `SiaFrameWindow`; прикладные настройки (`TileSettingsWindow`, `StreamSettingsWindow`) — `SiaSectionsSettingsWindow` с декларативными карточками без вкладок и «Готово». Темы и языки в шапке — выпадающие списки (`presentation: list`). Приватность — штатный `SiaPrivacyToggle` справа в шапке главного окна, формы подключения, сеанса и сканера; каноническая положительная опция манифеста `showSensitive` (`Ui/ClientPrivacy.cs`) зеркалит доменную `TileSettings.Mask`. В `ConnectionForm` сохранение вынесено в шапку (`SetHeaderPrimaryAction("ICON-042", ...)`), отмена — системный ×, нижние «Сохранить»/«Отмена» удалены; в `SiaFrameWindow` главное действие и `SetHeaderRight(...)` делят один правый слот шапки, не перекрывая друг друга. Подробности и живые проверки — в `README.md`.

Клиент удалённого рабочего стола SiaDesk. Программа разделена на слои так, чтобы логику
можно было проверять без окон, а окна — менять без переписывания логики.

## Оформление по Стандартам №1–№2 и SiaBlank

* `Ui/ThemeSpec.cs`, `Ui/ThemeManager.cs` — загрузка `themes/luma-1.json`, `vectra-9.json`, `kiber-7.json` и запись токенов `Fl…Brush` в ресурсы приложения. Цвета, радиусы, толщины рамок и шрифты интерфейса приходят только из темы; `KIBER-7` — светлая учебная, `VECTRA-9` — тёмная космическая с HUD и нулевыми радиусами.
* `Ui/Localizer.cs`, `lang/ru.json`, `lang/en.json`, `lang/zh.json` — одинаковый набор ключей для трёх языков. `Localizer.Instance[key]` и `SetLanguage(code)` обновляют окна без перезапуска и сохраняют `ui_language`; `ThemeManager.Apply` сохраняет `ui_theme`.
* `Ui/UiPreferences.cs` — дописывает `ui_theme` / `ui_language` в существующий `config.json`, не переписывая порт, книгу, квадраты, плитки и поток.
* `Ui/StandardWindow.axaml/.cs` — единая кастомная форма для всех вспомогательных окон: внешняя акцентная рамка, шапка SiaBlank, знак Sc, системные кнопки справа. `ApplicationSettingsWindow`, `ConnectionForm`, `NetworkScannerWindow`, `TileSettingsWindow`, `StreamSettingsWindow`, `SessionWindow` и диалоги наследуют её; главное окно использует ту же разметку шапки и рамки напрямую. Заголовок и подзаголовок шапки не обрезаются многоточием (`TextTrimming=None`).
* `Ui/SiaBlankStyles.axaml` — стили `Button.primary/ghost/headerIcon/sysBtn/langBtn/themeBtn/link/modeButton`, полей, списков и слайдеров `.aged`. `Button.modeButton` — обычная нейтральная контурная кнопка режима (как соседние); акцент (`FlAccentBrush` + контрастный знак `FlLogoFgBrush`) включает только класс `.viewOnly` для «Только просмотр», включая `:disabled`. `Ui/UiStyle.cs` — мост `.Themed(property, "Fl…")` для императивных форм.
* `Assets/icon-sc-master.svg`, `icon-sc.ico` (16–256 px) — фирменный знак **Sc**. `Assets/tray-sc-luma-1.png`, `tray-sc-kiber-7.png`, `tray-sc-vectra-9.png` — тот же знак в цветах трёх тем. При смене темы `MainWindow` сразу пересоздаёт `TrayIcon.Icon`.
* `MainWindow.axaml` — в шапке справа: стандартная кнопка приватности SiaGlobe.UI.Standard с парой ICON-004-1 ↔ ICON-004-2 (`Ui/StandardPrivacyIcons.cs`): перечёркнутый глаз при скрытых данных по умолчанию, открытый глаз при показанных, с парной сменой tooltip; переключает маску IP. Затем запуск SiaUpdater и шестерёнка настроек. `StandardWindow` получил необязательные слоты `HeaderCenterHost` и `HeaderRightHost` для специальных окон.
* `SessionWindow` — блок управления сеансом встроен по центру первой шапки SiaBlank; отдельной второй панели нет. Слева направо там идут кнопка режима, сворачивание панели, растягивание, выбор монитора, проводник, настройки потока, настройки программы и команды. Кнопка запуска SiaUpdater в окне подключения не дублируется — она остаётся в шапке главного окна. Кнопка режима (`Button.modeButton`) привязана к `ToggleControlCommand`: при `ControlOn` — нейтральная контурная мышь (`FlTextBrush`), иначе класс `.viewOnly` и канонический перечёркнутый ICON-004-1 (`Ui/StandardPrivacyIcons.cs`) на акценте (`FlLogoFgBrush`); `UpdateModeButton` также задаёт локализованный tooltip (`session.control.control_tip/view_tip/locked_tip`). Справа в шапке — только системные кнопки Windows: текстового бейджа режима, `StatusText` и `ReadoutText` там нет (IP/имя уже слева, состояние связи — в форме связи). Все значки ряда инструментов рисует `Glyph`: `Fill=null`, `StrokeThickness=1.75`, поле 24×24, включая папку, монитор, сетку, шестерёнку и команды. Глаз и мышь нормализованы в сетке с центром (12,12) и рисуются `Stretch=None`, чтобы непропорциональная геометрия мыши не прижималась к левому краю. По нижней границе развёрнутой панели поверх HeaderBar проходит двойной контрастный кант на всю ширину: белая линия 1 px и под ней чёрная 1 px (`ApplySessionPanelContrastEdge`), поэтому панель отделена и от светлого, и от тёмного удалённого экрана. Свёрнутый язычок (`TriangleHandle`) — полупрозрачный (Opacity 0.5 в покое, 1.0 при наведении) треугольник с чёрной рамкой 2 px и светлой полупрозрачной заливкой; состояние доступно через `/api/session-panel`, `/api/render?window=session`.
* `MainWindow.axaml` — кнопка доступа в карточках ПК (`Button.icon.accessMode`) при полном доступе показывает контурную мышь цвета `FlTextBrush`; при ограничении `.viewOnly` — перечёркнутый глаз ICON-004-1 цвета `FlLogoFgBrush` на квадратной AccentBrush-плашке `Border.accessPlate` внутри кнопки. Внешняя кнопка и её hit-target остаются 36×36 DIP, как у соседних фотоаппарата и шестерёнки, а плашка — 30×30 DIP с радиусом `ActionPlateRadius`, центрирована с зазором по 3 DIP со всех сторон, включая верх. Это не privacy-кнопка; логика `ToggleAccessCommand` не менялась. Значки лежат в `Viewbox` с `Canvas 24×24`, `StrokeThickness=1.75`, `Fill=null`.
* `MainBodyView.axaml` — плитки ПК в сетке и списочном режиме построены на `controls:SiaThemeCard` с `Classes="card tile"` и `IsSelected="{Binding IsSelected}"`. Обычная карточка — `FlPanelBrush`/`FlLineBrush` темой; выбранная `.selected` — `FlAccentBrush` ровно 2 px (VECTRA-9 — HUD-уголки `FlHudMode`), hover меняет только цвет контура. Локальные overlay-рамки и `SelectedTo*Converter` удалены. Текст карточки (папка, имя, моноширинный адрес и порт) идёт прямо по фону `FlPanelBrush`. Статус операции — `WarningText` во второй колонке строки `TilesTitle`, с `TextTrimming`. Тумблер «Папка на плитке» находится в едином `TileSettingsWindow` на `SiaSectionsSettingsWindow` → карточка «Содержимое плитки» → третья строка (`.sia`).
* `themes/`, `lang/`, `Assets/tray-sc-*.png` копируются рядом с exe через `SiaDeskClient.csproj`; `README.md`, `LICENSE`, `showcase/` описывают продукт.

## Слои

```
Models/       данные: Device, Folder, ConnectionBook, MonitorInfo, DeviceHealth, DeviceAccess
Services/     работа с миром: файлы, сеть, DPAPI, настройки, диалоги, журнал, буфер обмена
ViewModels/   состояние экрана и команды: MainViewModel, FolderViewModel, DeviceItemViewModel,
              SessionViewModel, ClipboardViewModel
Views/        XAML: MainWindow.axaml, SessionView.axaml (+ тонкий code-behind)
Controls/     поведение и конвертеры: перетаскивание, двойной щелчок, цвета, картинки
Composition/  AppBootstrapper — единственное место, где выбираются реализации сервисов
```

Правила, которые соблюдаются:

* `Models` не знают ни про UI, ни про JSON: формат книги живёт только в репозитории.
* `Services` не знают про контролы; исключение — `IDialogService`, он по определению
  открывает окна (это его работа).
* `ViewModels` не знают про Avalonia-контролы: картинка снимка передаётся как `byte[]`,
  во `Image` её превращает конвертер во View.
* `Views` не знают про HTTP, файлы, DPAPI и сокеты: только биндинги и команды.

## DI

`Program.Main` собирает контейнер через `Composition/AppBootstrapper.Build()`:

| Интерфейс | Реализация | Зачем |
|---|---|---|
| `ILogger` | `FileLogger` | журнал `template.log` (Program.Log остался адаптером) |
| `IConfigService` | `JsonConfigService` | `config.json` через System.Text.Json |
| `ISecretStore` | `DpapiSecretStore` | пароли `dpapi:<hex>` + энтропия (формат не менялся) |
| `IConnectionRepository` | `JsonConnectionRepository` | `siadesk_connections.json`: чтение, запись, папки, перенос, копия |
| `IScreenService` | `HttpScreenService` | вход на удалённый ПК, снимок экрана, папка `snapshots` |
| `IHealthService` | `HttpHealthService` | пинг всех ПК через `/api/health` |
| `IIpService` | `IpService` | локальный и внешний адрес этого ПК |
| `IUiSettingsService` | `SiaUiSettingsService` | шрифт и масштаб из старого `ui.json` (совместимость с Оформлением) |
| `IDialogService` | `AvaloniaDialogService` | окна: настройки, подключение, настройки плиток, сессия |
| `ISingleInstanceGuard` | `MutexSingleInstanceGuard` | одна копия на ПК, показ окна из трея |
| `IClipboardDevice` | `WindowsClipboardDevice` | буфер Windows: файлы, текст, PNG/CF_DIB, метка |
| `ClipboardPassport` | — | `PASSPORT.JSON`, пакеты, `PENDING.JSON` (без статики) |
| `IClipboardService` | `ClipboardService` | паспорт, передача, приём, просьбы службы, слежение |
| `IUiDispatcher` | `AvaloniaUiDispatcher` | возврат результатов в UI-поток из сервисов |
| `ICliCommand` | три команды | `--clip-passport`, `--passport`, `--clip-send` |
| `MainViewModel` | — | корень главного окна (singleton) |
| `ClipboardViewModel` | — | панели файлов, журнал буфера, ход передачи (singleton) |

HTTP-клиенты берутся из `IHttpClientFactory` (`ping`, `ip`, `local`, `screen`); `new HttpClient()`
в коде программы больше не встречается.

## Точки расширения

* **Новый транспорт** — реализовать `IScreenService`/`IHealthService` и заменить регистрацию
  в `AppBootstrapper`; ViewModel и View не меняются.
* **Новое окно** — добавить метод в `IDialogService` и его реализацию; ViewModel зовёт только интерфейс.
* **Новая карточка/плитка** — `DataTemplate` в `MainWindow.axaml` по типу ViewModel.
* **Новые размеры** — считаются в `MainViewModel` от `IUiSettingsService`, элементы получают их
  через свои свойства (`CardWidth`, `NameFontSize`, …), поэтому биндинги остаются локальными.

## Поведение и перетаскивание

* `Controls/Behaviors/TileDragBehavior` — attached-свойство `IsSource` на карточке: после сдвига
  на 6 px запускает `DragDrop.DoDragDropAsync` и показывает призрак (`DragGhost`).
* `Controls/Behaviors/TileDropBehavior` — приём сброса на окне: находит папку под курсором по
  визуальному дереву и вызывает `MainViewModel.MoveDeviceAsync`. Подсветка папки — свойство
  `FolderViewModel.IsDropTarget` + конвертер в шаблоне дерева.
* `Controls/Behaviors/DoubleTapBehavior` — двойной щелчок по карточке вызывает команду VM.

Приём сброса включается на всех нарисованных элементах: Avalonia ищет `AllowDrop` только у
самого глубокого элемента под курсором, а не у родителей.

## Этап 1 — буфер обмена на JSON-паспортах (`sia.passport/1`)

Основной путь буфера в SiaDeskClient 0.1.409+: **передаются только метаданные, а получатель
вставляет настоящий JSON-файл**. Байты содержимого буфера по сети не идут.

1. Наблюдатель буфера Windows (`IClipboardDevice`, `Services/ClipboardDevice.cs`) читает
   `CF_HDROP`, `CF_UNICODETEXT` и картинку (`PNG` либо `CF_DIB → PNG`). Для `CF_DIB` с
   `BI_BITFIELDS` цветовые маски после 40-байтного заголовка входят в смещение пикселей — без
   этого картинка из WinForms терялась. Своя метка `SiaDeskFileMarker` означает «файл положил
   сам SiaDesk», такие изменения не порождают обратный паспорт.
2. `Services/Stage1Passport.cs` строит `sia.passport/1`: `stage: 1`, `passport_id`
   (`<UnixTime>-<GUID>`), `sender_instance_id`, `direction`, `sender {role, instance_id, pc,
   user, program}`, `recipient.role`, `transport: "metadata-only"`, `items`, `totals`.
   Файл — `{name, type: "file", path, size, sha256}`; папка — рекурсивное дерево
   `{name, type: "folder", path, size, sha256, empty, files, folders, children}` с совокупным
   SHA-256; текст — `{name: "clipboard-text", type: "text", size, sha256, mime, preview}`;
   картинка — `{name: "clipboard-image.png", type: "image", size, sha256, mime: "image/png"}`.
3. `Services/ClipboardService.Stage1.cs` отправляет паспорт в службу
   `POST /api/passport/publish` (очередь «последний снимок побеждает») и следит за
   `GET /api/passport/current?role=client&instance=<ID>`. Служба хранит **один активный слот**;
   его `revision` растёт при каждой записи, `service_instance_id` меняется при перезапуске
   службы. `PASSPORT.JSON` рядом с программой — только последний локальный снимок.
4. Получатель пишет единственный файл `PassportActive\<passport_id>.json` рядом с exe
   (`%LOCALAPPDATA%\SiaGlobe\SiaDeskClient\PassportActive` — запасной путь, если папка
   программы read-only; под SiaPublish `SpecialFolder.LocalApplicationData` может указывать
   на недоступный systemprofile, поэтому сначала выбирается проверенная записью папка
   рядом с программой). Кэшируется только строка пути; перед каждым использованием
   `Directory.CreateDirectory` проверяет и при необходимости пересоздаёт папку — её
   удаление во время работы не должно ломать следующий приём,
   удаляет прежние JSON в этой папке и кладёт **настоящий файл** в буфер Windows (`CF_HDROP`,
   а не отложенное обещание). Дальше Проводник сам вставляет его по Ctrl+V / «Вставить» в выбранную
   папку. Отложенного рендера, хуков мыши и реакции на правый клик нет. Новый исходящий
   паспорт очищает прежний принятый staging-файл; трекер вставки (`TrackStage1Paste`)
   сравнивает появившийся в открытой папке файл побайтово и пишет в журнал факт вставки.
5. Старые потоковые методы отправки/приёма оставлены только для **явного** переноса из
   Проводника (кнопки «Копировать…», нижняя полоса прогресса) и автоматическим путём буфера
   больше не вызываются. Всплывающая форма буфера удалена из `SessionView.axaml`.

**Инспектор и ID.** В `ClipboardViewModel` — `InspectorVisible`, `InspectorClientId`,
`InspectorServerId`, `InspectorServiceId`, `InspectorPassportId`, `InspectorJson`,
`InspectorLastEvent`, `InspectorLog` (до 500 строк, новые сверху). Панель `ClipboardInspector`
в `SessionView.axaml` открывается кнопкой-глазом панели инструментов; при ширине 1536 px она
занимает 430 px, оставляя кадру больше половины. `ClearInspectorLogCommand` очищает только
журнал. Локальный API проверок: `/api/inspector?on=1|0`, `/api/inspector/state`,
`/api/inspector/clear`, `/api/inspector/auto?on=1|0`, `/api/passport/publish`.

`AppInfo.InstanceId` — новый `<UnixTime>-<GUID>` на каждый запуск, не сохраняется. Тонкая
полоса 24 px (`Ui/InstanceInfoBar.cs`) встроена под шапкой главного окна, в `StandardWindow`
(все дочерние формы) и в окно сеанса; текст моноширинный, кнопка копирования 24×24 с
контурным значком (`stroke 1.75`). В сеансе строка содержит ID клиента и подключённого сервера.
Видимость полосы — только `TileSettings.ShowInstanceIds` (общая для всех окон настройка;
чекбокс «Показывать номера клиента и сервера» в «Настройках SiaDeskClient» —
`ApplicationSettingsWindow`, карточка «Отображение»; в настройках плитки его нет;
`config.json → tiles.show_instance_ids` — ключ сохранён для совместимости с 0.1.437, по умолчанию `true`);
`TileSettings.Mask` (кнопка-глазик) полосу больше не скрывает. `TileSettings.Changed` сразу
перерисовывает полосу во всех окнах: `MainWindow.ApplyHeaderState` и `StandardWindow.RefreshHeader`.
Диагностика `/api/instance-ids` (`?on=0|1` — тот же путь чекбокса) отдаёт `show_instance_ids`,
`mask`, `main_bar_visible` и `bars` — по каждому открытому окну `Тип=1|0`.
Строки `instance.*`, `inspector.*`, `session.tool.inspector` есть в `lang/{ru,en,zh}.json`.

## Этап 2 — реальные байты после вставки JSON (`/api/stage2/*`)

Этап 1 остаётся этапом А: при копировании передаётся только паспорт. Этап 2 начинается
только после того, как `TrackStage1Paste` увидел байтово совпавший `<passport_id>.json`
в реально открытой папке Проводника (или на Рабочем столе). Файл-паспорт **не удаляется**
из целевой папки и остаётся рядом с переданными файлами и папками.

- В билдерах паспорта у файла/текста/картинки появился `res_id` (у файла — `f` + первые
  32 hex SHA-256 относительного пути; у текста `text`, у картинки `image`). При успешной
  публикации `RememberStage2Sources` сохраняет в памяти этого процесса карту
  `res_id → абсолютный исходный путь`, а для текста/PNG — снимок байтов. Сам копирующий
  код байты файлов не передаёт.
- **Служба 0.1.84**, `src/stage2.rs`: `POST /api/stage2/request` с вставленным паспортом
  и точной целью создаёт сессию; `GET /api/stage2/requests?role=…&instance=…` отдаёт
  просьбу только настоящему отправителю; `POST /api/stage2/chunk?passport_id&res_id&index`
  принимает строгий порядок кусков по 262144 байта (пустой файл — один пустой кусок),
  `GET /api/stage2/status`, `GET /api/stage2/res`, `POST /api/stage2/done`. Служба хранит
  `.part` до востребования, сверяет размер и SHA-256 каждого ресурса, после всех — статус
  `ready`; повторный запрос уже готовой сессии возвращает её без повторной загрузки.
- `ClipboardService.Stage2.cs` (клиент) и `PassportStage2.cs` (сервер): отправитель
  таймером/фоновым циклом забирает просьбу, читает исходники порциями по 256 КБ и шлёт
  их в службу. Получатель после `ready` скачивает каждый ресурс потоково в
  `файл.siadesk-part-<guid>` рядом с целью, считает SHA-256 на лету, проверяет размер и
  хеш, затем атомарно переименовывает в конечное имя. Ошибка удаляет только временный
  файл; уже принятые файлы и JSON остаются.
- **Дубли и конфликты.** Уже существующий файл с тем же размером и SHA-256 не качается
  повторно и учитывается как готовый. Файл с тем же именем, но другим содержимым
  сохраняется рядом как `имя (2).ext`, `имя (3).ext`…; занятое имя папки файлом получает
  `папка (2)`. Исходные файлы пользователя не перезаписываются. Повторная вставка того же
  паспорта в другую цель использует готовую сессию службы и снова раскладывает байты;
  в `TrackStage1Paste` сигнатура каждого уже обработанного целевого JSON запоминается,
  поэтому один и тот же файл не запускает цикл на каждом тике.
- **Текст/картинка.** Для паспорта без файлов/папок ожидание папки не нужно:
  `Stage2ReceiveAsync(autoContent:true)` сразу запрашивает байты, сверяет SHA-256 и
  восстанавливает реальное содержимое через `IClipboardDevice.Write` (текст/PNG/`CF_DIB`).
  Сервер делает то же через `ClipboardHost.PutContent`. Служебный JSON остаётся в
  `PassportActive`; в целевые папки он для text/image не копируется.
- **Отображение.** `PassportActivity` получил `Busy/Done/Total/Percent`;
  `ClipboardViewModel.Stage2Text/Stage2Percent/Stage2Busy/Stage2BarVisible` обновляются
  событиями `stage2-*`. Текст и прогресс видны в инспекторе буфера; нижняя плашка
  `Stage2StatusBar` и отдельное окно `Stage2ReceiveToast` удалены. На
  `stage2-wait`/`stage2-done`/`stage2-sent`/`stage2-error` `Busy=false` — полоса
  прогресса скрыта. `Stage2Text`/`Stage2StatusVisible` остаются для итогового текста
  инспектора и журнала. Состояние доступно в `/api/inspector/state` полями `stage2_text`,
  `stage2_percent`, `stage2_busy`, `stage2_visible`, `stage2_bar_visible`.
- **Короткое «Скопировано».** Успешный итог обмена (`sent`, `stage2-sent`, `stage2-done`)
  при подключённой службе (`Endpoint != null`) взводит `ClipboardViewModel.CopiedVisible`
  на 3 секунды (`CopiedNoticeSeconds`); таймер привязан к поколению `_copiedGeneration`,
  поэтому новое событие/ошибка/отключение отменяют прежний отсчёт. Любое не-успешное
  событие снимает отклик. `SessionWindow` показывает локализованный жирный оранжевый текст
  `session.copied` в зарезервированном слоте фиксированной ширины 100 px сразу справа от
  кнопки команд (ряд инструментов не сдвигается). Цвет — `colors.notice` → `FlNoticeBrush`
  (`#C2410C` в LUMA-1/KIBER-7, `#FF9F43` в VECTRA-9). Текст не перехватывает мышь,
  обновляется при смене языка и вне сеанса не виден.
  `stage2-wait` взводит 20-секундный таймер `PendingPasteActive` и кнопку инспектора
  «Отменить ожидание» (`CancelPendingPasteCommand`); по таймауту или отмене
  `CancelPendingPaste` обновляет `Stage2Text`, поздняя вставка передачу не запускает.
  `/api/inspector/state` дополнен `copied_visible`, `copied_text`, `pending_paste_active`,
  `wait_cancel_reason`, `wait_cancel_had_pending`.

## Явный потоковый перенос файлов из Проводника (sia.clipboard/3)

Для явных кнопок Проводника и панели файлов по-прежнему работает потоковый перенос
**кто → что → куда**: файлы идут частями с проверкой SHA-256 и полосой прогресса. Это
отдельный legacy-конвейер явного переноса, не автоматический буфер этапа 1.

**Номера узлов.** У каждой программы свой постоянный номер — «unix-время-ГУИД»:
у клиента это `book_number` в `config.json`, у службы `book_number` в её `config.json`,
у хозяина `AppInfo.BookNumber`. Номер пакета = `номер узла + время`, поэтому по имени
пакета сразу видно, чей он.

**Документ (один и тот же JSON в обе стороны):**

```json
{
  "$schema": "sia.clipboard/3",
  "id": "<номер узла>_<время>",
  "direction": "client-to-server | server-to-client",
  "from": { "role": "client", "node": "…", "pc": "…", "user": "…", "program": "SiaDeskClient" },
  "to":   { "role": "server", "node": "…", "pc": "…" },
  "data": { "files": { "total_files": 5, "total_folders": 1, "total_bytes": 9847296,
            "items": [ { "res_id": "r001", "type": "file", "path": "src\\a.bin", "size": 1024, "sha256": "…" },
                       { "res_id": "r002", "type": "folder", "path": "src\\пусто", "empty": true } ] } },
  "target": { "path": "" },
  "result": { "path": "", "files": 0, "folders": 0, "bytes": 0, "error": "", "finished": null }
}
```

**Правила, на которых всё держится:**

1. **Плоский список, никаких ZIP.** Папка — это набор файлов со своими относительными
   путями; пустая папка — отдельный элемент с `empty: true`. Получатель создаёт папки
   по путям и пишет файлы по одному.
2. **Сначала JSON, потом данные.** Пакет объявляется (`prepare`, состояние `declared`) —
   обе стороны видят, кто кому и что копирует; затем едут файлы (`chunk`), затем `ready`.
   В буфер и в папку-получатель данные попадают только когда пакет `ready`.
3. **Никаких подмен.** В буфер кладутся настоящие файлы, уже лежащие на диске.
   «Файл-паспорт вместо содержимого» и распаковка архивов при вставке убраны:
   именно они давали «один файл вместо пакета».
4. **Честный счёт.** Один файл не срывает остальные: причины отказов собираются и
   пишутся в журнал; итог — «готово: 5 из 5 файлов, 9,4 МБ» или «не удалось 2».
5. **Большой файл — поток и сразу на диск.** Проводник и буфер идут паспортным
   конвейером: `prepare` (манифест с `size` и `sha256`) → `chunk` по 256 КБ →
   `state=ready`. `SendPathsAsync` загружает куски и передаёт прогресс по общему
   объёму. Для «Клиент → Сервер» из Проводника в `target.path` указана папка
   сервера: служба на `prepare` создаёт корень, дерево подпапок и файлы нулевой
   длины, а каждый `chunk` пишет прямо в целевой файл (первый кусок создаёт или
   перезаписывает его, остальные пишутся по смещению). На последнем куске файл
   сразу сверяется по SHA-256 и считается принятым; отложенного переноса из
   внутреннего `clipboard\<id>` нет. Поэтому отмена или обрыв оставляют в цели
   новую папку, все завершённые файлы и частичный текущий файл. На `prepare`
   служба также возвращает `already_present` — `res_id` файлов, уже совпавших в
   цели по размеру и SHA-256; `SendPathsAsync` их пропускает, а `verify` сверяет
   цель целиком. Для «Сервер → Клиент» служба по `POST /api/clipboard/server-offer`
   собирает манифест и копирует байты серверных файлов в своё хранилище пакета,
   а клиент скачивает `api/clipboard/res` потоком в `target.path` с проверкой
   SHA-256. `FileCopy` остаётся построителем плана и человеческого итога.
6. **Роли.** `client` — SiaDeskClient, `server` — SiaDeskServer (и служба как её
   хранилище). В службе `gui` и `server` — одна и та же роль (алиас).
7. **Чистая нижняя полоса.** Под деревьями Проводника показывается одна полоса
   прогресса: текущий файл, счётчик, объём текущего файла и всего пакета, процент,
   две шкалы и справа только кнопка «Стоп». Дублирующей текстовой колонки
   «Статус: …» нет: направление и пути уже видны в шапках панелей и журнале.
   При нажатии «Стоп» полоса скрывается сразу (`TransferVisible=false`), даже если
   отмена ещё доходит до задачи. После успеха 100% и обновления панелей полоса
   остаётся 1,7 с и убирается; новый запуск или ошибка не дают старому таймеру её
   скрыть. Номер поколения `_transferGeneration` не пропускает запоздавшие события
   прогресса отменённого запуска — они не возвращают полосу на экран. После
   отмены, ошибки или успеха `RefreshAfterTransfer` перечитывает обе панели,
   раскрывает целевую папку и верхние папки переноса: принятые файлы видны без
   перезапуска и повторного открытия папки.
8. **Двухблочная шапка проводника (0.1.427).** Полноширинной служебной строки
   с `Сервер: http://…:<порт>` и текстовой кнопкой «Закрыть проводник» больше нет.
   Верхний ряд составляют две отдельные карточки на токенах `FlAccentSoftBrush`,
   `FlLineBrush`, `FlCardThickness` и `FlCardRadius`, зазор между ними ровно
   10 px. В левой: `СЕРВЕР - удалённый доступ` одной строкой (заголовок Bold,
   пояснение Normal), ниже текущий путь; акцентная кнопка «Копировать на клиент →»
   прижата к низу справа. В правой: акцентная кнопка «← Копировать на сервер»
   прижата к низу слева, блок `КЛИЕНТ - этот ПК` и путь выровнены вправо, а в
   правом верхнем углу — компактная квадратная кнопка закрытия с отступом 12 px
   слева. Её фон — `FlAlarmBrush` активной темы, форма — `FlButtonRadius`
   (в VECTRA-9 строго 0), внутри белый векторный `SiaButtonKit.Icons.Close`
   (ICON-008), tooltip локализован (`explorer.close`, RU/EN/ZH). Обе строки пути
   следуют глобальной кнопке приватности ICON-004-1 ↔ ICON-004-2: при скрытии
   показывается маркер «•••» вместо диска, имени пользователя и сегментов пути;
   при показе возвращается фактический путь. Маска только отображающая —
   `NavPane.PathText`, команды копирования и API состояния не меняются.
   Живая диагностика: `GET /api/explorer/header`.

**Где что лежит:**

| Что | Где |
|---|---|
| план и итог копирования | `Services/FileCopy.cs` |
| потоковый перенос по паспорту | `Services/ClipboardService.cs` (`SendPathsAsync`, `CopyServerPathAsync`, `DownloadToTargetAsync`) |
| паспорт и формат пакета | `Services/ClipboardPassport.cs` |
| отправка и приём пакета | `Services/ClipboardService.cs` |
| проводник (две панели, нижняя полоса прогресса) | `ExplorerView.cs`, `ViewModels/ClipboardViewModel.cs` |
| проверка без мышки | `--copy`, `--fetch`, `/api/explorer/copy`, `/api/explorer/open`, `/api/explorer/header`, `/api/explorer/cancel`, `/api/navigator/state` |

## Совместимость форматов

* `siadesk_connections.json`, формат 4: папка живёт по номеру —
  `folders[{id, name, parentId, parent}]`, у подключения `folderId` плюс прежний `group`.
  Запись двойная: номер — источник истины, имя — для показа и для старых копий программы.
  Чтение: `folderId` → имя `group` → корень («Без папки»); книга версии 3 без номеров
  читается по именам, номера выдаются один раз при старте (`EnsureFormat`, копия
  `siadesk_connections.v3.json` рядом).
* `root_name` — подпись корня, а не папка. Посторонние поля файла и записи подключения
  (`fps`, `quality`, `scale`, `mode`, `apps`, `note`, `format`, `code`) сохраняются как были.
* Пароли: `dpapi:<hex>` с энтропией `SiaDeskClient/connections/v1`; старые записи без соли
  читаются и при старте перешифровываются (`ISecretStore.MigrateFile`).
* Ключи устройств (`key`) — тоже секрет: `dpapi:<hex>` со своей энтропией
  `SiaDeskClient/keys/v1`, открытым текстом в книге не лежат. Старые открытые ключи
  переводит тот же `MigrateFile` при старте; в форму не показываются (пустое поле —
  «оставить прежний»), расшифровываются в памяти только на вход.

## Что осталось legacy и почему

| Что | Почему |
|---|---|
| `ConnectionForm`, `TileSettingsWindow`, `StreamSettingsWindow` | Оформлены на `StandardWindow`/SiaBlank и подключены через `IDialogService`; чтение книги/настроек по-прежнему идёт через репозиторий и `ClientConfig`, без смены формата данных. |
| `Secrets.cs` | Формат DPAPI оставлен как есть; снаружи к нему ходят только через `ISecretStore`. Перенос кода в сервис — механический, вместе с `ConnectionForm`. |
| `ApiServer.cs` | Локальное API для проверок. Окно, его ViewModel, окна сессии и буфер приходят в `Start(...)`; статики окон больше нет. |
| `SiaSettingsKit`/`SiaButtonKit` | Остались только как хранилище совместимых параметров `ui.json` (шрифт/масштаб/трей) и набор векторных данных иконок. Визуальную оболочку, цвета, кнопки и шапку больше не поставляют. |
| `SiaDeskClient.exe`, нативные dll, `template.log` и прочие файлы рядом с панелью | Рабочие артефакты и журнал самой программы, к слоям MVVM не относятся. |

Формы сессии (связь, команды, сетка квадратов, передача файлов) отдельных окон не открывают:
это состояния `SessionViewModel`, которые `SessionView.axaml` показывает поверх кадра внутри
окна подключения. Значки сессии — на кастомной панели окна по центру, выбор монитора — иконками
«1», «2», «Все» (один экран — одна иконка).

## Проверки

* `dotnet build SiaDeskClient.csproj -c Debug -r win-x64` — проверка синтаксиса; выпуск выполнен через SiaPublish (версия 0.1.398).
* Живая проверка 0.1.397: главное окно с плитками, настройки, форма подключения, настройки плиток, сетевой сканер и окно сеанса; переключение LUMA-1/VECTRA-9/KIBER-7, RU/EN/ZH и маски IP без перезапуска. `config.json` сохранил все исходные поля и принял `ui_theme`/`ui_language`.
* Приёмка по grep: `static MainWindow`, статические словари, `new HttpClient(` и статические
  `Current` у окон в коде программы отсутствуют.
* `MainWindow.axaml` — 236 строк XAML + 327 строк тонкого code-behind.
* `SessionView.axaml` — разметка сессии (кадр, курсор, плашки, кнопки) на биндингах;
  в code-behind только `WriteableBitmap`, координаты мыши и вызовы `InputClient`.

## Тесты

Проект `SiaDeskClient.Tests` (xUnit) лежит рядом: `..\SiaDeskClient.Tests`. Запуск:

```
C:\SiaGlobe\NoArhive\SiaSync\Tools\dotnet\dotnet.exe test SiaDeskClient.Tests\SiaDeskClient.Tests.csproj
```

Покрыто (40 тестов):

| Что | Проверяется |
|---|---|
| `JsonConnectionRepository` | запись/чтение книги с папками и устройствами, перенос плитки, добавление/переименование/удаление папки, пустая книга без файла, сохранение `fps/quality/scale/mode/apps` и служебных полей |
| `DpapiSecretStore` | шифрование-расшифровка `dpapi:<hex>`, чтение старых открытых паролей, `MigrateFile` переводит их в DPAPI |
| `HttpHealthService` | пинг через подменённый `HttpMessageHandler`: один ПК в сети, второй нет |
| `RelayCommand` / `AsyncRelayCommand` | команда уважает `CanExecute`, асинхронная ловит исключение и пишет в журнал |
| `SessionViewModel` | вход: роль admin + полный доступ → управление; роль user или доступ view → только просмотр; пустой пароль не ходит на сервер; мониторы иконками (один экран → «1», два → «1», «2», «Все»); подключение/отключение буфера; форма связи (подключение, обрыв, ошибка); переключение режима управления; форма команд требует канал ввода; сетка квадратов; кадр через `IScreenService` |
| `ClipboardService` | подключение/отключение, паспорт текста, отправка файлов (prepare → chunk → state), приём текста в буфер, паспорт → просьба службы → отдача файла, формат манифеста, `PENDING.JSON` переживает перезапуск |
| `ClipboardViewModel` | журнал с меткой времени, события передачи (окно, проценты, итог), `StateJson` без сервера, подсказка и адрес сервера |

Тесты не поднимают UI: сервисы принимают путь к папке, фабрику HTTP, буфер и журнал через интерфейсы.

## Следующие шаги (не блокируют стандарт оформления)

1. Выделить `ConnectionFormViewModel`: сейчас форма сама читает книгу и проверяет связь, хотя визуально уже стандартная.
2. Вынести оставшиеся nullable-предупреждения `StreamSettings`/`NetworkScannerWindow` (код 0.1.397 собирается без ошибок).
