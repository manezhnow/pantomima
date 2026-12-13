# Факты о Windows 11

Формат и статусы — в [README](README.md). Ссылки на D даны по коммиту `b21faae` (`crates/pantomima-backend-windows`),
на A и B — по разборам в `history/lineage/windows-backends.md` (папка проекта), на спайк N — по
`spikes/stack-bakeoff/driver-dotnet/NOTES.md`.

## Фокус и передний план

### win.uia.auto-set-focus
- **Факт:** `IUIAutomation2.AutoSetFocus` по умолчанию TRUE: перед Invoke, Toggle, SetValue и другими методами паттернов UIA ставит фокус на элемент, и это активирует неактивное окно. Курсор при этом не двигается. С `AutoSetFocus = FALSE` семантические действия окно вперёд не выводят.
- **Источник:** бейк-офф 9 декабря: 60 из 60 действий выводили окно WPF вперёд у обоих стеков (`spikes/stack-bakeoff/results/RUN-windows.md`); причина и починка в PR 71 (`results/windows-real/aot-focus-2026-12-09.md`: 0 из 60 после); [документация `AutoSetFocus`](https://learn.microsoft.com/en-us/windows/win32/api/uiautomationclient/nf-uiautomationclient-iuiautomation2-get_autosetfocus).
- **Проверка:** контракт-тест правила 22 на WPF-сцене (`PlatformContract.Actions_on_a_background_app_keep_the_foreground_and_the_cursor` в `tests/Pantomima.Platform.Windows.Contract`, через NativeAOT-драйвер): другое окно на переднем плане, после каждого fill, click и toggle `system.foreground` и курсор те же. Второй тест с `AutoSetFocus = TRUE` подтверждает причину (`AdapterTests.Uia_default_AutoSetFocus_takes_the_foreground`).
- **Статус:** подтверждён 9 декабря на XTR20220809 (Windows 11 26200).

### win.input.foreground-lock
- **Факт:** если последний ввод был у другого процесса, `SetForegroundWindow` (и вместе с `AttachThreadInput`) окно вперёд не выводит, и UIA `SetFocus` на окне тоже. Выводит пустой `SendInput` (нулевое движение мыши) и повтор. `SetFocus` на элементе выводит окно, но двигает клавиатурный фокус.
- **Источник:** A, `docs/mvp-windows-run.md:697-711` (таблица замеров); B `Interop/WindowActivation.cs`. В спайке N тесты фокуса оставались Inconclusive, пока фикстура не могла выйти вперёд из-за этой блокировки (`aot-focus-2026-12-09.md`).
- **Проверка:** e2e на WPF-сцене: фоновая сцена, другое окно с последним вводом; явное `app.activate` (или подготовка к вводу на переднем плане) выводит сцену вперёд за ≤ 1 с; без пустого ввода не выводит. В E это `locator.focus` (пустой `SendInput`, затем UIA `SetFocus`, движок подтверждает фокус перечитыванием): `KeyboardLayoutTests` и контракт-тесты клавиатуры на WPF-сцене.
- **Статус:** из истории (A), косвенно подтверждён 9 декабря.

### win.input.semantic-no-cursor
- **Факт:** семантические действия UIA (Invoke, Toggle, SetValue, SelectionItem.Select, ExpandCollapse) курсор не двигают; ввод указателем (`SendInput`) двигает и требует окна на переднем плане.
- **Источник:** бейк-офф 9 декабря: 0 перемещений курсора за 60 действий у обоих стеков (`RUN-windows.md`).
- **Проверка:** контракт-тест правила 22 сравнивает позицию курсора до и после каждого семантического действия.
- **Статус:** подтверждён 9 декабря.

## Сессия и права

### win.session.interactive
- **Факт:** UIA и `SendInput` работают только в интерактивной сессии: input desktop `Default`, сессия подключена, не на экране входа (LogonUI) и не в сервисной сессии 0. В отключённой RDP-сессии или под службой дерево пустое, а ввод уходит в никуда.
- **Источник:** A `EnvironmentPreflight.cs` (проверки window station, input desktop, LogonUI, захвата экрана); ADR 0006, обязательные строки каталога; проверка окружения 9 декабря (`docs/environment.md`): по ssh сессия 0, input desktop нет, UIA видит 0 окон; через задачу PantoRun в интерактивной сессии 1 — `Default` и 2 окна.
- **Проверка:** драйвер при старте проверяет сессию и сообщает в `hello`, чего не хватает; тест запускает драйвер из сервисного контекста (задача планировщика без входа) и ждёт `PermissionDenied` с подсказкой, а не пустое дерево.
- **Статус:** подтверждён 9 декабря (UTM Windows 11, `scripts/env/windows/check-session.ps1`).

### win.session.uipi
- **Факт:** UIPI не пускает ввод (`SendInput`, оконные сообщения) из процесса с меньшим уровнем целостности в процесс с большим: в приложение, запущенное от администратора, ввод из обычного драйвера не доходит, а `SendInput` не сообщает об ошибке.
- **Источник:** ADR 0006, обязательные строки каталога; документация Microsoft о User Interface Privilege Isolation.
- **Проверка:** e2e: WPF-сцена, запущенная с повышенными правами, и драйвер без них; клавиатурный ввод возвращает `PermissionDenied` с подсказкой, а не ложный успех.
- **Статус:** гипотеза (поведение задокументировано, в Pantomima не воспроизводилось).

## Чтение дерева

### win.uia.cache-request
- **Факт:** одно чтение поддерева окна через `CacheRequest` (TreeScope Subtree, control view, только нужные свойства) в десятки раз дешевле поэлементного чтения: на WPF-фикстуре полный снимок около 26 мс (N и R), на 7-Zip System32 2,6 с на runner после перехода с 2–4 чтений на одно.
- **Источник:** D `uia.rs` (`read_subtree`), PR #8 и #60; perf-заметка 3 декабря (`perf/windows-2026-12-03.md`); бейк-офф `RUN-windows.md` (snapshot_full p50 26 мс).
- **Проверка:** бюджет правила 11 на сцене со списком 10 000 строк и счётчик межпроцессных вызовов на чтение в тесте адаптера. **Тест:** `AdapterFactTests.A_read_of_a_whole_window_is_one_uia_call` (окно rows целиком и поддерево элемента — по одному вызову UIA) и бюджеты `WindowsBudgetTests`.
- **Статус:** подтверждён 3 и 9 декабря.

### win.uia.property-cost
- **Факт:** у MSAA-прокси SysListView32 каждое свойство стоит отдельного межпроцессного сообщения на строку: 2 свойства на 4669 строк 732 мс, все 23 — 2092 мс. Дороже всех `LocalizedControlType` (+260 мс) и `HasKeyboardFocus` (+172 мс). Фокус дешевле читать одним `GetFocusedElement`.
- **Источник:** perf-заметка 3 декабря, раздел «Почему большой Win32-список читается долго»; D `uia.rs:84` (`PROPERTIES`).
- **Проверка:** тест адаптера: `ReadSpec` без `LocalizedControlType` и `HasKeyboardFocus`; на сцене со списком время чтения с полным и узким набором свойств различается, порог из бюджета. **Тест:** `AdapterFactTests.Reads_cache_only_the_properties_the_spec_asks_for`: набор свойств CacheRequest по `ReadSpec`, без `LocalizedControlType`, `HasKeyboardFocus` только для Focused. Сравнение времени на SysListView32 остаётся за dogfood: в WPF-сцене Win32-списка нет.
- **Статус:** подтверждён 3 декабря (windows-latest).

### win.uia.tree-filter
- **Факт:** условие `CacheRequest.TreeFilter` (например `IsControlElement AND (условие селектора OR NativeWindowHandle != 0)`) у WPF и UWP исполняется в процессе приложения, и через границу процессов идут только совпадения. У Win32-прокси выигрыш небольшой: на 7-Zip `FindFirst` с фильтром 3,1 с против 2,2 с у полного чтения.
- **Источник:** A `FlaUiDriver.cs:872-889`, B `WindowsDriver.cs:933-946`; эксперимент E5 (`experiments/results/README.md`).
- **Проверка:** тест на WPF-сцене со списком 10 000 строк: `ReadSpec` с условием возвращает только совпадения, время в бюджете `findByName`.
- **Статус:** из истории (A, B), частично подтверждён E5. В E: `ReadSpec.Filter` → `TreeFilter` в адаптере, тест `AdapterTests.A_filtered_read_returns_the_matches_and_not_the_rest`.

### win.uia.subtree-e-fail
- **Факт:** некоторые окна отвечают E_FAIL на запрос поддерева с `CacheRequest`; для них нужен запасной путь (`FindAll` с областью Element) и отрицательный кэш, чтобы не повторять неудачный запрос.
- **Источник:** B `WindowsDriver.cs:36, 86-110, 120-170`; D `uia.rs` (`no_subtree`).
- **Проверка:** fake-платформа с окном, которое отвечает E_FAIL, и e2e, если найдётся реальное окно с таким поведением.
- **Статус:** из истории (B, D).

### win.uia.offscreen-win32-rows
- **Факт:** ячейки строки Win32-списка (SysListView32) прокси строит по сообщению на свойство; чтение ячеек всех строк папки 7-Zip на 4665 файлов стоило около 80 с на запрос. Строка вне экрана (`IsOffscreen`) читается без детей, сама строка с именем доступна селекторам.
- **Источник:** D `uia.rs:376-384` (`is_offscreen_win32_row`); dogfood 3 декабря, блокер 2 (`count()` 75–84 с).
- **Проверка:** e2e на 7-Zip в dogfood и тест `contentUnread` на сцене (Win32-список в WPF-сцене не воспроизводится, поэтому факт проверяет dogfood).
- **В E:** `ReadSpec.ContentUnread`; адаптер не спускается в строку вне экрана (видимость по границам). Тесты: `AdapterTests.A_content_unread_read_leaves_the_cells_of_off_screen_rows_out` и контракт `Snapshot_leaves_the_cells_of_off_screen_rows_unread`. Экономия на Win32-списке (чтение ячеек всё ещё идёт в одном CacheRequest) не замерена; замер в бэклоге (pending.md, dogfood на 7-Zip).
- **Статус:** подтверждён 3 декабря.

### win.wpf.virtualized-rows
- **Факт:** у виртуализирующего списка или грида WPF в дереве есть только реализованные строки (на гриде 5000 строк — 26). Строку вне экрана находит `ItemContainerPattern.FindItemByProperty(Name|AutomationId)` (строка 4000 меньше чем за 1 мс), `VirtualizedItemPattern.Realize` вводит её в дерево; `GridPattern.RowCount` даёт число строк без чтения. Обход по одной строке стоит 1,8–2,5 с. У Win32-списка 7-Zip `ItemContainerPattern` нет.
- **Источник:** эксперименты E5 и E6, PR #69 (поиск строки 4000 за 156 мс холодным, выбор 180 мс); A `docs/mvp-windows-run.md:490` (763 мс на 10 000 строк); B `WindowsDriver.cs:405-525`.
- **Проверка:** e2e на WPF-сцене со списком 10 000 строк: `getByRole('row', {name})` для строки вне экрана находится и выбирается в бюджете; `count` строк возвращает 10 000, а не число реализованных.
- **Статус:** подтверждён 3 декабря (E5, E6).
- **В E:** `IItemLookup` (`Find` = FindItemByProperty, `Realize` = Realize + ScrollIntoView, `Count` = Grid.RowCount). Контракт-тесты `Count_of_rows_is_every_row_of_the_virtualized_table` и `Click_on_a_row_far_below_brings_it_into_view_and_selects_it`. У строки DataGrid только для чтения Invoke (начать правку) падает, поэтому активация строки идёт через SelectionItem. Контейнеры cTrader отвечают на `FindItemByProperty(AutomationId)` E_INVALIDARG (9 декабря, consstable 5.12): адаптер считает это «не найдено» в этом контейнере, движок пропускает контейнер, который не может искать, и действует по тому, что нашло чтение (`A_container_that_refuses_lookups_is_skipped_and_the_click_goes_on`). Любое HRESULT-исключение вызова UIA (source-gen COM бросает `ArgumentException`, а не `COMException`) `Uia.Call` переводит в ошибку порта с именем вызова.

### win.wpf.isoffscreen
- **Факт:** у `DataGrid` WPF (.NET 10) реализованная строка за нижним краем видимой области сообщает `IsOffscreen = true`, строки внутри неё — `false`. Виртуализация реализует только видимые строки и одну частично видимую (20 строк на гриде высотой 385 px), запаса строк вне экрана нет. Прежняя формулировка из спайка N («`IsOffscreen` равен `!IsVisible`, прокрученная строка не offscreen») для `DataGrid` не подтвердилась; для других списков WPF не проверялась.
- **Источник:** спайк N, NOTES «How I read the spec», п. 5 (прежняя формулировка); прогон CI PR 93 9 декабря (`E windows e2e`, job 148496303498): строки 1–19 `offscreen=False`, строка 20 с границами (377,552)–(630,571) при нижнем крае грида 552 — `offscreen=True`.
- **Проверка:** e2e на экране rows. **Тест:** `AdapterFactTests.Wpf_datagrid_rows_below_the_viewport_are_offscreen`: читает `IsOffscreen` и границы всех реализованных строк; строки в видимой области не offscreen, строки целиком под ней — offscreen.
- **Статус:** подтверждён в новой формулировке 9 декабря (CI windows-latest); прежняя формулировка опровергнута для `DataGrid`.

### win.uia.document-role
- **Факт:** текстовая область Блокнота Windows 11 — UIA `Document` (в D роль `pane`), поэтому `getByRole('textbox')` её не находит без сопоставления Document с textbox.
- **Источник:** dogfood 3 декабря, проблема 7; ADR 0008 (один словарь ролей).
- **Проверка:** таблица ролей адаптера: юнит-тест `Document → textbox` и e2e на Блокноте в dogfood. **Тест:** `AdapterFactTests.Document_reads_as_a_textbox`.
- **Статус:** подтверждён 3 декабря.

### win.uia.raw-view-only-content
- **Факт:** у части WPF-интерфейсов (вид Algo в cTrader) содержимое есть только в raw view: имена, значения и кнопки отсутствуют в control view, у многих `IsOffscreen = true`, хотя они на экране, а рядом в raw view лежат скрытые копии списков других вкладок с нулевыми границами. Видимость надо определять по границам и пересечению с окном, а не только по `IsOffscreen`.
- **Источник:** проба Algo 9 декабря (`docs/probes/algo-visibility.md`, условие 2; дампы `docs/probes/algo/windows/`).
- **Проверка:** WPF-сцена с элементом, который виден только в raw view и врёт `IsOffscreen`, и со скрытой копией с нулевыми границами; селектор находит видимый, `expect.visible` верен для обоих. Пока в E: адаптер читает raw view (`AdapterTests.Reads_the_raw_view_where_template_text_lives`: подпись кнопки WPF есть только там) и считает видимость по границам и пересечению с окном (`VisibilityTests`); элемента, который врёт `IsOffscreen`, в сцене ещё нет. Строгость, действия и `expect` visible/enabled/text при нескольких совпадениях смотрят только на те, что на экране (`Decisions.Visible`): скрытые копии не делают селектор неоднозначным; `count` считает все. Тесты движка `Hidden_copies_do_not_make_a_selector_strict` и `Two_visible_matches_stay_strict_and_only_hidden_ones_are_waited_for`.
- **Статус:** подтверждён 9 декабря (cTrader 5.10.22, XTR20220809).

### win.webview2.uia
- **Факт:** содержимое WebView2 (Chromium) UIA отдаёт в том же обходе окна целиком: текст и кнопки с Invoke. AutomationId там почти нет, а CSS-классы генерируются, поэтому локатор строится по роли и имени. Monaco в WebView2 виден только в raw view и offscreen.
- **Источник:** проба Algo 9 декабря, раздел «Веб-содержимое».
- **Проверка:** dogfood на приложении с WebView2 (справка cTrader или любое WebView2-окно): `getByRole('button', {name})` внутри страницы находит и нажимает кнопку.
- **Статус:** подтверждён 9 декабря.

### win.wpf.borderless-window-name
- **Факт:** WPF называет окно в UIA по его содержимому, если у содержимого есть имя (например, кнопка с текстом), и по `Title`, только если у содержимого имени нет. Рамка на это не влияет: окно с `WindowStyle=None` и окно с рамкой с кнопкой «Close overlay» внутри оба называются «Close overlay». Поэтому `window=<заголовок>` такое окно не находит.
- **Источник:** сцена фикстур E, PR 75 (`fixtures/scene/`, оверлей без рамки); прогон CI PR 93 9 декабря: окно с рамкой и кнопкой тоже назвалось «Close overlay», а не заголовком (первая формулировка связывала это с отсутствием рамки).
- **Проверка:** окно WPF в процессе теста. **Тест:** `AdapterFactTests.A_wpf_window_is_named_after_its_content`: без рамки и с рамкой с кнопкой — имя кнопки, с рамкой и безымянной панелью — `Title`. Поиск окна по заголовку HWND (`GetWindowText`) — отдельная работа адаптера.
- **Статус:** подтверждён 9 декабря (CI windows-latest).

### win.uia.titlebar-chrome
- **Факт:** у окна верхнего уровня (и у WPF) UIA показывает неклиентский `TitleBar` (ControlType 50037) с `MenuBar "System"` и кнопками Minimize, Maximize/Restore и Close, и в control view, и в raw view. Без исключения `getByRole('button')` считает и их: на форме сцены 6 кнопок вместо 3.
- **Источник:** дамп cTrader из пробы Algo (`docs/probes/algo/windows/00-trade.txt`: `TitleBar #TitleBar` с тремя `Button`); адаптер E, PR этого факта.
- **Проверка:** `AdapterTests.Reads_leave_out_the_title_bar_and_the_slider_parts` (только Save, Cancel, Publish) и контракт-тест `Count_by_role_finds_the_three_buttons` на WPF-сцене (`tests/Pantomima.Platform.Windows.Contract`). Адаптер пропускает поддерево `TitleBar` при чтении; окно закрывает `app.close`.
- **Статус:** подтверждён 9 декабря (дамп cTrader); тест на WPF-сцене в CI windows-latest.

### win.wpf.slider-parts
- **Факт:** WPF `Slider` показывает в дереве UIA части своего шаблона: две безымянные `RepeatButton` (ControlType Button) и `Thumb`. Без исключения `getByRole('button')` на форме сцены находит 5 кнопок (Save, Cancel, Publish и две без имени), а на других платформах таких детей у слайдера нет.
- **Источник:** CI windows-latest, PR 85 (первый прогон e2e: `role=button` дал 5, у двух лишних имя пустое); FlaUI `Slider` берёт кнопки крупного шага у WPF-слайдера из его детей-Button.
- **Проверка:** `AdapterTests.Reads_leave_out_the_title_bar_and_the_slider_parts` и контракт-тест `Count_by_role_finds_the_three_buttons` на WPF-сцене. Адаптер читает слайдер как лист; значение меняется через RangeValue (фаза 2).
- **Статус:** подтверждён 9 декабря (windows-latest).

### win.ctrader.history-grid-no-peer
- **Факт (опровергнут 10 декабря):** «у грида History нет automation peer». Грид есть: это обычный `DataGrid` с `DealListDataGrid_AId` (`DealListView.xaml`), как и у Positions. Содержимое вкладки пропадает из UIA, когда cTrader запущен без `allowautomation=true`; см. `win.ctrader.allowautomation`.
- **Источник:** прогон 9 декабря (прежняя формулировка); прогон 10 декабря с `allowautomation=true`: под History `DealListDataGrid_AId` с DataItem (EURUSD, Sell, 04/12/2026 12:53:28.748).
- **Проверка:** S09 в `GateScenarios` (cTrader, `allowautomation=true`).
- **Статус:** опровергнут 10 декабря.

### win.ctrader.allowautomation
- **Факт:** cTrader строит свои automation peer только в режиме автотестов: аргумент командной строки `allowautomation=true` и пользовательская переменная окружения `ctrader-test-tools=1` одновременно. Без аргумента вкладка TradeWatch, выбранная после старта, остаётся в UIA со старым содержимым (под History висит дерево Positions с границами `[8,8 -8x-8]`, своих строк нет), а строки Market Watch не называют символ (`FinderSymbolViewSymbolName_AId` нет). Обычный WPF `TabControl` в той же схеме обновляет дерево, так что это поведение cTrader, а не WPF. cTrader.UITests запускают приложение с этим аргументом.
- **Источник:** исходники cTrader 5.12 (`origin/desktop/5.12`): `DetachableTabItem.OnCreateAutomationPeer` — `if (!ShowTestTools || !AllowAutomation) return base.OnCreateAutomationPeer(); return new DetachableTabItemAutomationPeer(this);`; `MarketWatchSymbolView` — та же проверка; `DesktopArgumentsProvider.AllowAutomation` читает `allowautomation` (`StartupArgumentKeys.UIAutomationParam`); `DebugToolsProvider.ShowTestToolsKey = "ctrader-test-tools"`; `CTraderCommandLineArgumentsBuilder` в UITests добавляет `allowautomation=true `. Прогон 10 декабря, XTR20220809, consstable 5.12.60498: с аргументом S03, S09 и S14 проходят, без него падают. Повтор на чистом WPF (`TabControl`, смена вкладки) дерево обновляет.
- **Проверка:** `run.ps1` отказывается запускать сьют, если у процесса cTrader в командной строке нет `allowautomation=true`. Сценарии S03, S09, S14 читают элементы, которые есть только в этом режиме. В CI не прогнать (cTrader на раннере нет).
- **Статус:** подтверждён 10 декабря (cTrader 5.12).
- **В E:** ничего в движке: это условие запуска приложения. В режиме автотестов текст типа счёта — «Demo •» (с U+2022), сьют сравнивает часть до точки.

### win.wpf.collapsed-stale-bounds
- **Факт:** свёрнутый WPF-элемент (Collapsed `ContentControl`, закрытый `Expander`) остаётся в raw view UIA вместе с потомками, и у них остаются последние границы, а `IsOffscreen = true`. В cTrader список поиска Market Watch — свёрнутая копия списка All symbols на том же прямоугольнике: две кнопки «Forex (Spot)» с `WatchlistToggleButton_AId` и одинаковыми границами `[8,482 562x43]`, одна с `IsOffscreen = false`, другая с `true`. Строки закрытой категории тоже сохраняют границы, поэтому число строк «на экране по границам» не меняется при раскрытии.
- **Источник:** прогон S14 10 декабря, XTR20220809, cTrader 5.12.60498 (raw view с `IsOffscreen` и цепочкой родителей); `MarketWatchView.xaml`: видимость списка поиска — `Filter.Text` через `NotEmptyStringToVisibleEmptyToCollapsedConverter`.
- **Проверка:** тесты движка `A_collapsed_copy_that_keeps_its_bounds_does_not_make_a_selector_strict` и `The_platform_flag_alone_never_hides_a_match`; `AdapterFactTests.Reads_cache_only_the_properties_the_spec_asks_for` (с `Offscreen` адаптер кэширует и `IsOffscreen`). На cTrader — S14.
- **Статус:** подтверждён 10 декабря (cTrader 5.12).
- **Ещё один вид (10 декабря, S20):** после поиска Market Watch без результата список поиска показан (текст не пустой), а в нём остаются переиспользованные строки `FinderSymbolViewSymbolName_AId` со старыми границами и `IsOffscreen = false`; `IsOffscreen = true` только у свёрнутых групп-Expander над ними. На экране строк нет, по границам их 8–15. Движок такие строки от настоящих не отличает: флаг предка UIA он не использует (в Algo он врёт, `win.uia.raw-view-only-content`).
- **В E:** адаптер читает `IsOffscreen` в `RawNode.ReportedOffscreen`. Видимость по-прежнему по границам (`win.uia.raw-view-only-content`: в Algo `IsOffscreen` врёт), но если на экране по границам несколько совпадений, `Decisions.Visible` убирает те, что UIA называет offscreen, и никогда не убирает все. S14 проверяет раскрытие по состоянию кнопки категории (`Checked`), а не по числу строк.

### win.wpf.hidden-owned-window
- **Факт:** закрытое окно-диалог WPF (окно ордера cTrader после Escape или Close) скрывается, а не уничтожается: Win32 `IsWindowVisible` = false, но UIA держит его под окном-владельцем с последними границами и `IsOffscreen = false`, вместе с потомками. По границам оно «на экране»: кнопка Place order закрытого окна видна движку, а при следующем открытии `{role: window, has: Place order}` даёт strict на два окна.
- **Источник:** прогон S26 10 декабря, XTR20220809, cTrader 5.12.60498: snapshot показывал `window "Place order - consstable cTrader"` без offscreen, `EnumWindows` — окно без `WS_VISIBLE`. Там же: Invoke кнопки Close в заголовке этого окна проходит и ничего не закрывает, закрывает только клик указателем.
- **Проверка:** `VisibilityTests.Bounds_inside_a_window_that_Win32_does_not_show_are_offscreen`; на cTrader — S26 и S30 (окно ордера открывается второй раз за прогон).
- **Статус:** подтверждён 10 декабря (cTrader 5.12).
- **В E:** адаптер читает `NativeWindowHandle` у вложенных окон; если Win32 окно не показывает, окно и всё внутри него offscreen.

### win.wpf.clipped-by-ancestor
- **Факт:** панель WPF, которая сжимается (свёрнутая боковая панель cTrader 5.12), не меняет границы своего содержимого: потомки сохраняют полные границы и `IsOffscreen = false`, хотя на экране их нет. Поиск Market Watch в свёрнутой панели «виден», а клик указателем в его центр попадает в график рядом с полосой иконок.
- **Источник:** прогон 10 декабря, XTR20220809, cTrader 5.12.60498, профиль Pantomima: `MenuControl_AId` шириной 39 px в свёрнутом виде (380 px в развёрнутом), его потомок `MarketWatchSearchTextBox_AId` с границами x 5–240; клик по Trade при уже открытом Trade сворачивает панель. После клика в «поле» фокус оставался на графике.
- **Проверка:** `VisibilityTests.Bounds_whose_centre_is_outside_an_ancestor_are_offscreen`; на cTrader — S19 и S03 после свёрнутой панели.
- **Статус:** подтверждён 10 декабря (cTrader 5.12).
- **В E:** адаптер передаёт вниз пересечение границ предков-контейнеров (роли other и group) внутри окна; пустые границы не режут. Элемент, чей центр вне этого пересечения, offscreen. Вкладка (tabitem), пункт меню и combobox не режут: дети вкладки — её страница под заголовком (сетка Positions под `PositionsTab_AId`), дети меню и combobox — выпадающие списки. Окно (и вложенное окно) начинает своё пересечение заново.

### win.uia.budget-trims-the-walk
- **Факт:** `snapshot` с `depth` или `maxNodes` на Windows стоит почти столько же, сколько полный: адаптер читает дерево одним вызовом `ElementFromHandleBuildCache` с `TreeScope.Subtree`, и этот вызов забирает всё поддерево; глубина и бюджет узлов обрезают только обход уже прочитанного кэша и размер ответа.
- **Источник:** прогон 10 декабря, cTrader 5.12.60498, S27: полный снимок 824 мс, снимок `depth: 6, maxNodes: 300` — 835 мс; `WindowsPlatform.Read` (`TreeScope.Subtree` при `MaxDepth != 0`).
- **Проверка:** S27 (`part.ElapsedMs` не больше полного).
- **Статус:** подтверждён 10 декабря (cTrader 5.12).
- **В E:** не исправлено. Дешёвое частичное чтение потребовало бы кэша по уровням (несколько межпроцессных вызовов), что на неглубоком бюджете может оказаться и медленнее; кандидат на отдельную задачу.

### win.ctrader.filtered-offscreen-read-hangs
- **Факт:** после поиска в Market Watch, который ничего не нашёл (`QQZZXX7`), `locator.expect hidden` на `FinderSymbolViewSymbolName_AId` не получает ответа: `ElementFromHandleBuildCache` упирается в таймаут при любом бюджете (30 с дважды подряд), ошибка «app busy». В том же состоянии `locator.count` на тот же селектор отвечает за 0,7 с, полный `snapshot` — за 1 с, а управляемый UIA-клиент (System.Windows.Automation) с тем же фильтром (raw view И (id ИЛИ строки)) и свойствами BoundingRectangle, IsOffscreen, NativeWindowHandle, Name читает 59 узлов за 0,64 с. Значит, интерфейс cTrader не занят: виснет именно чтение адаптера, отфильтрованное и с полями offscreen.
- **Источник:** 10 декабря, cTrader 5.12.60498, профиль Pantomima, драйвер ветки claude/project-thread-5rlw60; S20 падал в пробных раундах 4, 5 и 9.
- **Проверка:** вручную через JSON-RPC (`locator.expect`, `timeoutMs: 30000`). S20 больше не зовёт `expect hidden` на этих строках, да они для него и не годятся: строки свёрнутой копии списка сами отвечают `IsOffscreen = false` (offscreen только их свёрнутые предки) и выглядят видимыми при любом поиске; S20 проверяет, что пустой поиск не добавляет строк.
- **Статус:** открыт. Причина в адаптере не найдена: следующий шаг — по одному убирать из запроса IsOffscreen, NativeWindowHandle, BoundingRectangle и сравнить с запросом без фильтра.
- **В E:** не исправлено.

### win.ctrader.deep-tree
- **Факт:** в режиме автотестов дерево главного окна cTrader глубиной около 40 уровней. Каждый уровень снимка — два уровня JSON (объект узла и массив детей), а System.Text.Json по умолчанию пускает 64, поэтому `snapshot` падал с `JsonException: A possible object cycle was detected`.
- **Источник:** прогон 10 декабря: все 15 сценариев упали в `OneTimeSetUp` на первом `snapshot`.
- **Проверка:** `ProtocolTests.A_snapshot_200_levels_deep_crosses_the_wire` (красный до исправления с той же ошибкой).
- **Статус:** подтверждён 10 декабря.
- **В E:** `WireLimits.MaxDepth = 512` на обоих концах: генерация JSON, разбор запроса в драйвере и разбор ответа в клиенте.

## Ожидание и события

### win.uia.events-cost
- **Факт:** подписка на события UIA по всему рабочему столу добавляет 8–11% к времени прогона и даёт 140–180 событий в секунду во время действий, около 0 в покое. Подписка только на целевое окно и только на время ожидания дешевле.
- **Источник:** A `docs/mvp-windows-run.md:601-614, 628-640`.
- **Проверка:** перф-тест движка на WPF-сцене: ожидание по событиям окна против опроса, время прогона контракт-сьюта с подпиской не выше бюджета.
- **Статус:** из истории (A).

### win.uia.timeouts
- **Факт:** `IUIAutomation2.ConnectionTimeout` и `TransactionTimeout` ограничивают ожидание ответа провайдера; без них вызов к зависшему приложению висит долго. D: 2 с на соединение, 5 с на транзакцию, 20 с на чтение большого поддерева. `UIA_E_TIMEOUT` (0x80131505) значит «приложение занято», а не «элемента нет».
- **Источник:** D `uia.rs:45-49, 166-170`; B `WindowsDriver.cs:28, 42-43` (2 с); ADR 0006, правило 21.
- **Проверка:** контракт-тест правила 21 на сцене с инъекцией зависания: вызов укладывается в таймаут вызова + 500 мс и возвращает `Busy`, а не `Gone`.
- **Статус:** из истории (B, D).
- **В E:** адаптер ставит ConnectionTimeout и TransactionTimeout (`IUIAutomation2`) из `Budget` перед каждым вызовом. Контракт-тест `Calls_on_a_hung_app_end_within_their_timeout` (экран faults, кнопка hang): expect, click и fill с таймаутом 1 с возвращают `timeout` не позже 1,5 с.

### win.uia.error-codes
- **Факт:** элемент пропал: `UIA_E_ELEMENTNOTAVAILABLE` 0x80040201, `ERROR_INVALID_WINDOW_HANDLE` 0x80070578, `RPC_E_DISCONNECTED` 0x80010108, `RPC_S_SERVER_UNAVAILABLE` 0x800706BA и `E_UNEXPECTED` 0x8000FFFF после выхода процесса (Store-Блокнот). `UIA_E_ELEMENTNOTENABLED` 0x80040200 значит «элемент недоступен», а не пропал. Двусмысленный код при `IsWindow(root) == false` — тоже пропал.
- **Источник:** D `uia.rs:160-163`; B `UiaCallFailures.cs:11, 25-40`; dogfood 3 декабря (сырая ошибка 0x80040200).
- **Проверка:** юнит-тест классификатора ошибок адаптера по таблице кодов и e2e: действие на закрытом окне сцены даёт `Gone`, на отключённой кнопке — `NotActionable`. **Тест:** `AdapterFactTests.Uia_error_codes_map_to_port_failures` (таблица кодов); e2e на закрытом окне — вместе с правилом 21.
- **Статус:** из истории (B, D), 0x80040200 и E_UNEXPECTED подтверждены 3 декабря.

## Ввод

### win.input.typing-pacing
- **Факт:** если отправить строку одним `SendInput`, WPF и Блокнот могут переставить символы. Надёжно: один символ на `SendInput` и пауза 5 мс.
- **Источник:** B `Input/KeyboardInput.cs:10, 21-31` и `ARCHITECTURE.md:15`.
- **Проверка:** e2e на WPF-сцене: ввод 200 символов клавиатурой в поле с логом полученного ввода, порядок совпадает 20 раз из 20. Это единственная пауза, которую правило 4 разрешит в адаптере с пометкой `// pacing: win.input.typing-pacing`.
- **Статус:** из истории (B).

### win.input.packet-order
- **Факт:** символ, отправленный через `KEYEVENTF_UNICODE` (VK_PACKET), может прийти в приложение со значением более позднего пакета, если тот уже стоит в очереди, пока приложение ещё не разобрало первый: на русской раскладке «привет, мир! abc» пришло как «привет, мир! cbc» (CI, WPF-сцена, дважды: 2026-12-09 и 2026-12-10, оба раза первый случай ru в классе). Порядок вставки сохранился, подменилось значение первого пакета. Надёжно: следующий символ отправлять только после того, как поток окна ответил на `WM_NULL` через `SendMessageTimeout`, то есть вернулся к своей очереди; тогда в очереди приложения не больше одного неразобранного пакета.
- **Источник:** падения `Chords_and_text_do_not_depend_on_the_layout("ru")` в E windows e2e (job 148591162198 и 149076132286). Воспроизвести не удалось: 40 повторов в одном окне, 25 и 50 свежих запусков со свежей загрузкой раскладки, задержка UI-потока 40 мс на нажатие дали 0 расхождений. Механизм внутри Windows/WPF (где берётся символ VK_PACKET при трансляции) не подтверждён.
- **Проверка:** e2e `KeyboardLayoutTests.Latin_on_the_russian_layout_arrives_as_typed_many_times`: 50 раз «abc xyz» на русской раскладке, при расхождении тест печатает лог ввода сцены. `Chords_and_text_do_not_depend_on_the_layout` тоже печатает лог ввода при падении.
- **Статус:** наблюдение в CI, защита в адаптере; механизм не подтверждён.

### win.input.extended-keys
- **Факт:** стрелки, Home, End, PageUp, PageDown, Insert и Delete нужно слать с `KEYEVENTF_EXTENDEDKEY`; без флага при включённом Num Lock сочетание с Shift превращает их в клавиши цифрового блока.
- **Источник:** B `KeyboardInput.cs:98-108`.
- **Проверка:** e2e на сцене: Num Lock включён, Shift+стрелка выделяет текст в поле; лог ввода показывает ожидаемые клавиши.
- **Статус:** из истории (B).

### win.input.layout
- **Факт:** символ переводится в клавишу через раскладку окна на переднем плане (`VkKeyScanEx`, `ToUnicodeEx` с её HKL); символ, которого в раскладке нет, отправляется как `KEYEVENTF_UNICODE`. Аккорды задаются физическими клавишами, иначе на AZERTY и русской раскладке `Mod+A` попадает не туда.
- **Источник:** B `KeySendDecision.cs`, `ForegroundKeyboardLayout.cs`; ADR 0006, правило 17.
- **Проверка:** e2e правила 17 на сцене с русской и AZERTY раскладками: `press('Control+A')` выделяет всё, `fill` печатает строку без искажений. Тест: `KeyboardLayoutTests` в `tests/Pantomima.Platform.Windows.Contract` (экран faults, `switch-layout`, затем `locator.type`, `Mod+A` и `keyboard.type` через NativeAOT-драйвер; лог ввода сцены показывает `key-down vk:0x41 mods:ctrl` и ни одного `text ф`).
- **Статус:** из истории (B).

### win.input.double-click-merge
- **Факт:** два отдельных клика в одну точку в пределах времени двойного клика система склеивает в двойной клик, если у событий нулевые метки времени.
- **Источник:** B `DoubleClickSeparation.cs`; D `uia.rs` (`mouse()` с `time: 0`).
- **Проверка:** e2e на сцене: два `click` указателем по чекбоксу подряд дают два переключения, а не двойной клик (лог ввода сцены).
- **Статус:** гипотеза для D, мера из B.

### win.input.dpi
- **Факт:** границы UIA и координаты `SendInput` совпадают на всех мониторах только при per-monitor-v2 DPI awareness процесса драйвера (физические пиксели).
- **Источник:** D `uia.rs:394-397`; A проверял 100/125/150% (`docs/mvp-windows-run.md:133-176`).
- **Проверка:** e2e на сцене при масштабе 150%: клик указателем по центру кнопки попадает в неё.
- **Статус:** из истории (A, D); в D нет теста на нескольких DPI.
- **В E:** клик указателем: SetCursorPos + SendInput в физических пикселях, как границы UIA. Per-monitor-v2 задаёт манифест драйвера (`src/Pantomima.Driver/app.manifest`), конструктор адаптера, а `EnsurePhysicalPixels` переключает поток, если он в другом контексте, перед каждым вызовом UIA и кликом. Перед кликом курсор проверяется (`GetCursorPos`): если он не там, куда его ставили, клик не отправляется, ошибка называет DPI. 9 декабря на cTrader при 150 % клик ушёл в точку, масштабированную примерно в 1,5 раза (вкладка Trade открыла соседнюю иконку), до манифеста и проверки потока. Тесты: `Pointer_click_reaches_the_app_as_mouse_input` (100 % на windows-latest) и `The_driver_is_per_monitor_v2_dpi_aware_on_every_thread`. Масштаб 150 % в CI не проверяется (раннер всегда 100 %): **гипотеза**, пока сценарии cTrader на 150 % не пройдут.

### win.uia.invoke-silent-noop
- **Факт:** `Invoke` и `LegacyIAccessible.DoDefaultAction` могут вернуть успех и ничего не сделать (пункт Algo в боковом меню cTrader), `SelectionItem.Select` — тоже (строки экземпляров). Такие элементы достижимы только кликом указателем по центру видимых границ.
- **Источник:** проба Algo 9 декабря, условия 1 и 3.
- **Проверка:** WPF-сцена с кнопкой, у которой Invoke — no-op, а клик работает (инъекция сбоя): движок видит отсутствие эффекта, возвращает `SuspectedNoop` и, если указатель разрешён, кликает и подтверждает эффект.
- **Статус:** подтверждён 9 декабря (cTrader).
- **В E:** `via: "auto"` повторяет кликом указателя в центр видимых границ идемпотентный маршрут, чей proof не подтвердился в окне эффекта: `SelectionItem.Select` и `ExpandCollapse` (proof несёт нужное состояние). Ответ `route: "pointer"`, эффект проверяет тот же proof. Invoke и Toggle не повторяются: они не идемпотентны, а у Invoke нет proof, так что «успех без эффекта» на нём движок не видит; для таких элементов клиент явно просит `via: "pointer"` (`ClickAsync(ClickVia.Pointer)`). `via: "semantic"` не кликает никогда. Fill не повторяется: клик не вводит значение. Контракт-тест `A_select_without_effect_is_repeated_by_the_pointer_and_proven` на экране сцены effects (Select у элементов списка — no-op, клик выбирает).

### win.window.transparent-overlay
- **Факт:** прозрачное окно уведомлений поверх приложения (`PopupNotificationWindow` в cTrader) перехватывает клик указателем по цели под ним, хотя визуально цель свободна.
- **Источник:** проба Algo 9 декабря, «Находки».
- **Проверка:** сцена «окно поверх цели» с прозрачным окном: hit-test перед кликом находит чужое окно, действие возвращает `NotActionable` с подсказкой, а не клик в перекрытие.
- **Статус:** подтверждён 9 декабря (cTrader).
- **В E:** перед кликом указателем движок спрашивает `IPointerInput.HitTest` (ElementFromPoint и подъём по raw view до цели); если сверху другое, поднимает окна приложения без активации и проверяет снова, а потом ждёт до дедлайна и отказывает `not_actionable` с описанием того, что сверху (правило 16). Перекрытием считается только другое окно верхнего уровня: если `WindowFromPoint` даёт окно, внутри которого цель, клик идёт, даже когда `ElementFromPoint` ответил соседом (в cTrader 9 декабря он отвечал элементом `other` того же окна над вкладкой Algo, и клик ложно отказывал). Контракт-тест `Pointer_click_on_a_covered_target_is_refused_with_what_covers_it` на экране faults.

## Окна и процессы

### win.window.owned-dialogs
- **Факт:** модальные и owned-диалоги (Font, Save As, «Сохранить изменения?») UIA кладёт под окно-владельца, а не на верхний уровень, поэтому их нужно добавлять в корни (по `GetWindow(GW_OWNER)` из `EnumWindows`). Пока диалог открыт, владелец отключён (`IsWindowEnabled == false`, `WindowInteractionState == BlockedByModalWindow`).
- **Источник:** dogfood 3 декабря, блокер 1; D `uia.rs:743-790, 897-910`; B `WindowsDriver.cs:528-545`.
- **Проверка:** e2e на WPF-сцене с модальным диалогом: `window=<заголовок диалога>` находит его, действие на владельце во время модального окна возвращает `NotActionable` с подсказкой.
- **Статус:** подтверждён 3 декабря (корни); блокировка владельца из истории (B).

### win.window.popup-classes
- **Факт:** контекстные меню и всплывающие окна часто — owned-окна, чей корневой элемент не `Window`, а `Menu` или `Pane`: классы `#32768`, WPF `Popup`, у WinUI 3 (Блокнот Windows 11) XAML-окна всплывающих элементов. Фильтр «только ControlType Window» их теряет.
- **Источник:** D `uia.rs:767-772` (`is_xaml_popup`); perf-заметка 3 декабря (контекстное меню Блокнота не в UIA); B `WindowsDriver.cs:1025-1028`.
- **Проверка:** e2e на WPF-сцене: открыть контекстное меню, `getByRole('menuitem')` находит его пункты; dogfood на Блокноте Windows 11.
- **Статус:** подтверждён частично (WPF и Win32 меню находятся, контекстное меню WinUI 3 в D найдено после правки, перепроверить в E).

### win.window.wm-close
- **Факт:** под захватом мыши `WindowPattern.Close` и `SC_CLOSE` теряются, а `PostMessage(WM_CLOSE)` закрывает окно. Store-приложение вежливый `taskkill` не закрывает (2 с ожидания, потом /F).
- **Источник:** A `docs/mvp-windows-run.md:713-724`; B `WindowsDriver.cs:1031-1060`; эксперимент E3 (close около 2,2 с).
- **Проверка:** e2e: `app.close` сцены во время drag указателем закрывает её через `WM_CLOSE` за ≤ 1 с; то же для Калькулятора.
- **Статус:** из истории (A), Store-часть подтверждена E3.

### win.store.frame-pid
- **Факт:** окно Store-приложения — `ApplicationFrameWindow`, которым владеет общий `ApplicationFrameHost.exe`. Процесс приложения — у дочернего `Windows.UI.Core.CoreWindow` (или по AUMID, когда рамка свёрнута и CoreWindow на верхнем уровне). Без этого `app=<pid>` видит окна всех Store-приложений.
- **Источник:** эксперимент E3 (main 10/10 падений, прототип 10/10 успехов); B `Interop/TopLevelWindows.cs:25-94`; D `uia.rs:424-450`.
- **Проверка:** e2e на Windows-VM: Калькулятор при открытом Блокноте, `app=<pid>` видит только Калькулятор, `close` закрывает его.
- **Статус:** подтверждён 3 декабря (E3, Win11 VM). В E: `TopLevel.VisibleUnownedWindows` берёт и рамку `ApplicationFrameWindow`, внутри которой `CoreWindow` принадлежит процессу; подтверждено 9 декабря на XTR20220809 (окно Калькулятора найдено в рамке `ApplicationFrameHost`, снимок с кнопками). Кнопки Калькулятора лежат глубже 2 уровней: `depth 2` даёт только окно, TitleBar и group.

### win.store.launch-stub
- **Факт:** `calc.exe`, `notepad.exe` и `mspaint.exe` в Windows 11 — заглушки, которые передают запуск упакованному приложению и сразу завершаются. Надёжный запуск — `IApplicationActivationManager::ActivateApplication(AUMID)`, он возвращает pid приложения без угадывания окна по заголовку.
- **Источник:** dogfood 3 декабря; perf-заметка (ожидание передачи окна 3 с, потом 0,5 с); `history/lineage/windows-backends.md`, R2; ADR 0006, фаза 2 (процессы с AUMID).
- **Проверка:** e2e на Windows-VM: `app.launch` по AUMID Калькулятора возвращает pid `CalculatorApp.exe` и первое окно меньше чем за 1,5 с.
- **Реализация в E:** `app.activate` (`IPackagedApps`) через `ActivateApplication`. Если возвращённый процесс стартовал раньше вызова, это открытая копия пользователя (single-instance), и драйвер отвечает `not_owned`, а не берёт её.
- **Уточнение (9 декабря, XTR20220809, Windows 11 26200, Calculator 11.2607):** `ActivateApplication` с `AO_NOERRORUI` у Калькулятора возвращает `0x80040904`, хотя приложение стартует; с `AO_NONE` — `S_OK` за 230–270 мс (Paint работает с обоими флагами). Драйвер передаёт `AO_NONE`; неизвестный AUMID и так даёт `0x80073CF1` без диалога. Калькулятор многоэкземплярный: повторная активация запускает вторую копию, а не возвращает открытую, так что проверка «уже запущено» срабатывает только у single-instance пакетов (на реальном пакете не проверена).
- **Статус:** подтверждён 9 декабря на XTR20220809: `app.activate` по AUMID Калькулятора — pid `CalculatorApp.exe` за 230–270 мс, `app.close` за 60 мс, копия пользователя не тронута. В CI e2e идёт, если задан `PANTOMIMA_E2E_AUMID` (на windows-latest Калькулятора нет).

### win.process.job-object
- **Факт:** процессы, запущенные драйвером, надо держать в job object и опознавать по handle и времени старта, а не по имени или PID: иначе `launch` может подхватить или закрыть открытое приложение пользователя.
- **Источник:** ADR 0006, правило 18; D `driver/apps.rs` (`taskkill` и разбор строк), ревью 8 декабря.
- **Проверка:** e2e правила 18 (`ProcessTests`): открытая пользователем копия сцены не закрывается при `close`, при закрытии stdin драйвера и при убийстве драйвера; запущенная драйвером закрывается во всех трёх случаях (при убийстве драйвера её завершает job object с `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`).
- **Реализация в E:** у каждого запущенного приложения свой job object; процесс создаётся `CREATE_SUSPENDED`, кладётся в job и только потом запускается, так что его дочерние процессы тоже в job. Закрытие и kill идут через handle и job (`TerminateJobObject`), никогда через pid или имя; порт `IProcesses` принимает для них только `LaunchedProcess`.
- **Статус:** реализовано (правило 18), проверяется e2e на windows-latest.

## Захват экрана и поставка

### win.capture.printwindow
- **Факт:** `PrintWindow(PW_RENDERFULLCONTENT)` снимает окно даже за другими окнами, включая содержимое DirectComposition; если не сработал, запасной путь — `BitBlt` с экрана (только видимая часть).
- **Источник:** D `capture.rs:1-67`; спайк N (тот же способ).
- **Проверка:** e2e на сцене: снимок окна, перекрытого другим окном, совпадает со снимком без перекрытия по контрольным пикселям сцены. **Тест:** `DriverFactTests.A_covered_window_is_captured_as_if_uncovered`: клиентская область перекрытой сцены совпадает со снимком до перекрытия (меньше 3% пикселей).
- **Статус:** из истории (D).

### win.dotnet.builtin-com-not-aot
- **Факт:** встроенный COM-интероп .NET (`Interop.UIAutomationClient`, `ComImport`) несовместим с trimming и NativeAOT. Trimmed-сборка собирается без предупреждений, но выключает `BuiltInComInterop.IsSupported` и падает при первом `new CUIAutomation8()`. Анализаторы AOT этого не ловят. Работает source-generated COM (`[GeneratedComInterface]`).
- **Источник:** спайк N, NOTES («AOT and trim findings», «UIA through source-generated COM»); PR 71 (NativeAOT 10 МБ, холодный старт 14,6 мс, контракт 15/15).
- **Проверка:** CI собирает драйвер Windows через NativeAOT и гоняет контракт-сьют на AOT-сборке; ArchTests запрещают `ComImport` в проектах E. **Тест:** `ArchitectureTests.Rule4_no_ring_uses_built_in_com_interop` и `DriverFactTests.The_driver_is_a_NativeAOT_binary_that_reads_uia`.
- **Статус:** подтверждён 9 декабря.

### win.dotnet.aot-toolchain
- **Факт:** с .NET SDK 10.0.301 restore NativeAOT падает на NU1903 (уязвимость в `Microsoft.DotNet.ILCompiler` 10.0.9, GHSA-p3jp-9v83-76w9), если предупреждения — ошибки; шаг линковки требует `vswhere.exe` в PATH (`C:\Program Files (x86)\Microsoft Visual Studio\Installer`).
- **Источник:** `spikes/stack-bakeoff/results/windows-real/aot-focus-2026-12-09.md`.
- **Проверка:** CI-сборка NativeAOT на windows-latest с закреплённой версией SDK; факт закрывается, когда обход больше не нужен. **Тест:** `DriverFactTests.The_driver_is_a_NativeAOT_binary_that_reads_uia`: драйвер в e2e — нативный бинарник без CLI-заголовка, собранный шагом CI с обходами.
- **Статус:** подтверждён 9 декабря.
