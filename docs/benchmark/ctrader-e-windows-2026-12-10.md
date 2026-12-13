# 15 сценариев cTrader на Windows через C#-клиент E (10 декабря 2026)

Продолжение [прогона 9 декабря](ctrader-e-windows-2026-12-09.md). Там 4 сценария (S03, S07, S09, S14) не проходили и были
записаны как ограничения cTrader. Здесь разобрана причина каждого, и все 15 проходят.

## Итог

3 раунда подряд, без ретраев: **45 из 45** (15 из 15 в каждом раунде). Флейков 0, кражи фокуса 0. Раунд идёт 2,42–2,53 мин
вместе с запуском `dotnet test`, порог G10 (3 мин) соблюдён.

| # | Сценарий | pass / fail / inconclusive | медиана, с | макс, с | курсор |
| --- | --- | --- | --- | --- | --- |
| 1 | C218453 счёт | 3 / 0 / 0 | 1,57 | 1,63 | |
| 2 | C289876 Trade → Algo → Trade | 3 / 0 / 0 | 3,01 | 3,01 | двигается |
| 3 | C238847 поиск | 3 / 0 / 0 | 5,89 | 5,94 | |
| 4 | C218710 окно ордера | 3 / 0 / 0 | 4,51 | 4,82 | |
| 5 | C229131 цены Sell/Buy | 3 / 0 / 0 | 1,45 | 1,50 | |
| 6 | C218661 SL/TP | 3 / 0 / 0 | 2,48 | 3,42 | |
| 7 | C218664 Close у позиции | 3 / 0 / 0 | 2,44 | 2,56 | |
| 8 | C219628 баланс | 3 / 0 / 0 | 1,50 | 1,59 | |
| 9 | SRE History | 3 / 0 / 0 | 2,92 | 3,17 | |
| 10 | SRE limit | 3 / 0 / 0 | 1,53 | 1,63 | |
| 11 | C219419 период графика | 3 / 0 / 0 | 43,81 | 45,03 | двигается |
| 12 | C218896 тема | 3 / 0 / 0 | 2,56 | 2,58 | |
| 13 | C219044 Algo | 3 / 0 / 0 | 3,54 | 3,67 | двигается |
| 14 | C239439 категории | 3 / 0 / 0 | 8,02 | 8,04 | |
| 15 | C249043 Ctrl+Q | 3 / 0 / 0 | 7,46 | 7,71 | |

В режиме автотестов cTrader отвечает медленнее: сценарии, которые проходили и 9 декабря, идут на 0,5–1,5 с дольше
(дерево глубже и больше). S11 по-прежнему главный кандидат на ускорение. Гейт G2–G3 (10 раундов) в этот день не гонялся.

## Почему 4 сценария падали

| Сценарий | Причина | Что сделано |
| --- | --- | --- |
| S03 поиск в Market Watch | cTrader строит automation peer строк Market Watch только в режиме автотестов (`allowautomation=true`) | cTrader запущен с аргументом; сценарий считает видимые строки `FinderSymbolViewSymbolName_AId` с именем EURUSD |
| S09 строки History | то же: без аргумента содержимое выбранной вкладки TradeWatch остаётся старым, грид History в UIA не появляется | грид `DealListDataGrid_AId` с DataItem; сценарий считает видимые строки |
| S14 категории All symbols | то же для имён категорий; после него ещё две вещи: список поиска — свёрнутая копия All symbols на том же прямоугольнике, а строки закрытой категории сохраняют границы | тай-брейк в движке по `IsOffscreen`; сценарий проверяет раскрытие по состоянию кнопки категории, а не по числу строк |
| S07 кнопка Close у позиции | на демо-счёте не было открытых позиций | для прогона открыта одна позиция GBPUSD Buy 0,01 лота через окно ордера отдельным скриптом, после прогона закрыта; `Safety.Forbidden` сьюта не менялся |

Режим автотестов cTrader включается двумя условиями сразу: аргумент `allowautomation=true` и пользовательская переменная
`ctrader-test-tools=1`. Код в исходниках 5.12 (`origin/desktop/5.12`):

- `cTrader.Views.Windows/Apps/TradeApp/MainWindowViews/DetachableTabItem.cs`:
  `if (!ShowTestTools || !AllowAutomation) return base.OnCreateAutomationPeer(); return new DetachableTabItemAutomationPeer(this);`
- `MarketWatchSymbolView.cs` — та же проверка, иначе стандартный peer без имени символа;
- `cTrader.Views.Windows/Deployment/DesktopArgumentsProvider.cs:57` читает `allowautomation`
  (`StartupArgumentKeys.UIAutomationParam`);
- `cTrader.UITests/UITests.Windows/Services/CTraderCommandLineArgumentsBuilder.cs:18`:
  `stringBuilder.Append("allowautomation=true ");`.

Факты: `win.ctrader.allowautomation` (прежний `win.ctrader.history-grid-no-peer` опровергнут),
`win.wpf.collapsed-stale-bounds`, `win.ctrader.deep-tree` в [windows.md](../platform-facts/windows.md).

## Что изменилось в движке

- **Глубина JSON.** В режиме автотестов дерево cTrader глубиной около 40 уровней, а System.Text.Json пускает 64 уровня
  JSON, то есть 32 уровня дерева. Первый `snapshot` падал с `A possible object cycle was detected`, и все 15 сценариев
  падали в `OneTimeSetUp`. Теперь `WireLimits.MaxDepth = 512` на обоих концах. Тест
  `ProtocolTests.A_snapshot_200_levels_deep_crosses_the_wire`.
- **Свёрнутые копии.** Адаптер читает UIA `IsOffscreen` в `RawNode.ReportedOffscreen`. Видимость по-прежнему считается
  по границам, но когда на экране по границам несколько совпадений, `Decisions.Visible` убирает те, что UIA называет
  offscreen, и никогда не убирает все. Тесты `A_collapsed_copy_that_keeps_its_bounds_does_not_make_a_selector_strict`,
  `The_platform_flag_alone_never_hides_a_match`.

## Что изменилось в сьюте

- `run.ps1` не запускает сьют, если cTrader запущен без `allowautomation=true`;
- тип счёта в режиме автотестов читается как «Demo •», сьют сравнивает часть до U+2022;
- категории Market Watch называются по классу активов брокера: «Forex (Spot)», «Metals (Spot)», «Oil (Spot)»,
  «Cryptocurrencies», и кликаются по `WatchlistToggleButton_AId` с точным именем.

## Сделки

Один раз за день, только на демо-счёте и только для S07: перед кликом проверен тип счёта «Demo», через окно ордера
(`CreateNewMarketOrderButton_AId` → объём 0,01 → `Button_PlaceOrder_AId`) открыта позиция GBPUSD Buy 0,01 лота по
1,30273. После прогонов закрыта ровно она. Позиции облачного cBot Martingale не трогались. Сам сьют по-прежнему ничего не
открывает и не закрывает.

## Стенд

| | |
| --- | --- |
| Машина | XTR20220809, Windows 11 Pro 25H2 (26200), один монитор 3840×2160, масштаб 150% |
| Приложение | consstable cTrader 5.12.60498, запущен с `allowautomation=true`, `ctrader-test-tools=1`, демо-счёт |
| Pantomima | ветка `claude/project-thread-e79t0g` от main 7cd5b0b, драйвер NativeAOT win-x64 |
| Объём | 3 раунда × 15 сценариев, без ретраев |
