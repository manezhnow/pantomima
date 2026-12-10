# Поведенческие сценарии cTrader на E: три раунда, демо-сделка и путь агента (10 декабря 2026)

Прогон набора `Pantomima.Client.CTrader` (S01–S15 гейта и S16–S30 поведения из [BEHAVIOURS.md](../../clients/dotnet-e/tests/Pantomima.Client.CTrader/BEHAVIOURS.md))
на собственном экземпляре cTrader стенда (профиль Pantomima, демо-счёт …460), клики только указателем (ADR 0009). Плюс
S30 (демо-сделка 0,01 лота) дважды и путь агента `scripts/e/ctrader-mcp-gate.py` дважды.

## Итог

- **C#, 3 раунда: 54 из 54 в каждом** (29 сценариев cTrader и 25 тестов защиты счёта без cTrader; S30 в раунды не входит).
  S07 во всех трёх раундах `blocked`: на демо-счёте нет открытых позиций, читать нечего.
- **Кражи фокуса нет (G7):** 0 из 87 запусков сценариев на C#, 0 из 30 на пути MCP. Курсор двигают только сценарии с
  кликом указателем (15 из 29, как и задумано ADR 0009); путь MCP курсор не трогает.
- **S30 (сделка): позиция открылась, но закрыть её suite не может — нужен ответ Романа.** S30 теперь сам вводит 0.01 в
  поле объёма окна ордера и нажимает Place order, только когда поле читается обратно как 0.01. Открытие работает: в
  15:01:35 UTC открылась одна позиция GBPUSD Buy 0.01 по 1.29564. Закрыть её нельзя: на этом профиле кнопка (×) строки
  открывает не закрытие, а окно Quick Trade с условиями, которые надо принять галочкой. Принимать условия suite не
  будет, поэтому позиция открыта до сих пор, а два повторных S30 не запускались (см. «Сделки»).
- **Путь MCP, 2 прогона: 11 pass, 3 known, 1 blocked в каждом.** Known — S02, S11, S13 (XT-19738), как и ожидалось; S07
  blocked (нет позиций). Но все три known падают с «app busy» на `locator_expect`, то есть на том же зависании чтения
  движка: подтвердить по ним, что XT-19738 ещё не исправлен, этот прогон не может.
- **Клик указателем подтверждает эффект в 9 из 11** проб (вкладки, переключатель звука, закрытие списка периодов).
  «unverified» остаются клик в поле поиска (в дереве ничего не меняется) и клик, открывающий список периодов (он
  открывается отдельным всплывающим окном).

## Сценарии на C# (3 раунда)

Раунды 1 и 2 — `artifacts/ctrader/final/round-1..2`, раунд 3 — `artifacts/ctrader/final-r3/round-1` (повтор, см. «Стенд»).

| Сценарий | Что проверяет | Итоги | Медиана, с | Макс, с | Фокус украден | Курсор двигался |
| --- | --- | --- | --- | --- | --- | --- |
| S01 | cTID account is signed in (read-only) | 3 pass | 0.95 | 0.97 | 0 | 0 |
| S02 | Trade → Algo → Trade | 3 pass | 3.67 | 3.70 | 0 | 3 |
| S03 | Search a symbol in Market Watch | 3 pass | 9.71 | 9.74 | 0 | 3 |
| S04 | Order window opens and closes without an order | 3 pass | 5.10 | 5.15 | 0 | 3 |
| S05 | Sell and Buy prices read as numbers (no order) | 3 pass | 0.99 | 1.00 | 0 | 0 |
| S06 | Positions grid has SL/TP columns and rows (no modify) | 3 pass | 1.61 | 1.61 | 0 | 0 |
| S07 | Close button per position is present (not pressed) | 3 blocked (нет позиций) | 1.57 | 1.63 | 0 | 0 |
| S08 | Balance and equity read as numbers | 3 pass | 0.96 | 1.01 | 0 | 0 |
| S09 | History tab shows rows | 3 pass | 2.15 | 2.16 | 0 | 3 |
| S10 | Chart limit-order controls and volume read (no order) | 3 pass | 0.97 | 1.07 | 0 | 0 |
| S11 | Change chart period, then restore it | 3 pass | 43.43 | 44.73 | 0 | 3 |
| S12 | Switch colour theme, then back | 3 pass | 3.86 | 3.92 | 0 | 3 |
| S13 | Algo opens its cBots page (Add instance is web content) | 3 pass | 3.33 | 3.34 | 0 | 3 |
| S14 | All symbols: a category expands and collapses | 3 pass | 7.29 | 7.44 | 0 | 3 |
| S15 | Ctrl+Q collapses and expands the main menu | 3 pass | 6.54 | 7.09 | 0 | 0 |
| S16 | strict: a click that matches two charts' period buttons | 3 pass | 2.97 | 3.27 | 0 | 0 |
| S17 | timeout: expect visible on a control that does not exist | 3 pass | 1.02 | 1.03 | 0 | 0 |
| S18 | cancel: a 30 s expect cancelled after 300 ms | 3 pass | 1.42 | 1.48 | 0 | 0 |
| S19 | keyboard: type into the search, then Control+A and Backspace | 3 pass | 15.31 | 15.37 | 0 | 3 |
| S20 | empty result: a search that finds nothing | 3 pass | 11.74 | 11.93 | 0 | 3 |
| S21 | within + has: Sell and Buy of each chart, the chart picked by its symbol | 3 pass | 6.69 | 7.02 | 0 | 0 |
| S22 | live data: wait for the next tick of a chart's price | 3 pass | 3.01 | 3.15 | 0 | 0 |
| S23 | popup: a chart's symbol list opens, is read and closes | 3 pass | 18.92 | 18.95 | 0 | 3 |
| S24 | focus: SetFocus refused on the Watchlists tab fails at once naming it; a click gives the search field the focus; the Positions tab takes it by SetFocus | 3 pass | 4.76 | 4.77 | 0 | 3 |
| S25 | virtualized: count rows by the grids' own counts | 3 pass | 2.86 | 2.90 | 0 | 3 |
| S26 | modal form: in the order window Stop loss enables its field (nothing placed) | 3 pass | 11.68 | 12.00 | 0 | 3 |
| S27 | partial read: snapshot with depth and maxNodes against the full tree | 3 pass | 1.89 | 1.91 | 0 | 0 |
| S28 | selectors: the History tab by testId, by role and name, by text | 3 pass | 3.46 | 3.77 | 0 | 0 |
| S29 | checked: the sound switch turns off and on again | 3 pass | 5.08 | 5.16 | 0 | 3 |
| S30 | demo trade: open 0.01 lots, find the new row, close exactly it | в раундах не запускается (нужен PANTOMIMA_CTRADER_TRADE=1), см. ниже | — | — | — | — |

Самые долгие — S11 (43 с: .NET читает всё дерево на каждом шаге ожидания и дважды переключает кнопку периода, как и в
отчёте фазы 3), S23 (19 с: группа в списке символов открывается и закрывается обратно) и S19 (15 с: ввод по клавише).

## Сделки (S30, демо …460)

| Время, UTC | Что | Символ | Объём | Цена | Баланс | Итог |
| --- | --- | --- | --- | --- | --- | --- |
| 15:01:17 | баланс до | — | — | — | $10 007.70 | — |
| 15:01:35 | открыта (Place order в окне ордера, объём введён и прочитан как 0.01) | GBPUSD Buy | 0.01 лота | 1.29564 | — | открыта |
| сразу после | закрытие: (×) строки | GBPUSD | 0.01 | — | — | не закрыта: открылось окно условий Quick Trade |
| 15:03:27 | тест восстановления, снова (×) | GBPUSD | 0.01 | — | $10 007.70 | не закрыта, тест ложно сказал «закрыта» (сравнивал строку с P&L) — исправлено |
| 15:07 | тест восстановления после исправления | GBPUSD | 0.01 | — | — | честно упал: «открылось окно условий Quick Trade, позиция открыта» |

Позиция GBPUSD Buy 0.01, открытая 10/12/2026 19:31:33 по времени стенда, остаётся открытой. Окно условий каждый раз
закрывалось его крестиком, ничего не отмечено. Чтобы S30 закрывал свою позицию, на профиле Pantomima нужно один раз
принять условия Quick Trade — это решение Романа. Другого пути закрыть позицию у движка нет: двойного клика и правого
клика (окно позиции, контекстное меню) в нём нет.

## Путь агента (MCP)

`scripts/e/ctrader-mcp-gate.py --pid 11188` поверх `pantomima-driver mcp`, клики семантические (без указателя).

| Прогон | pass | known | blocked | fail | Вызовов tools | Медиана вызова | Медиана snapshot | Первый snapshot |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | 11 | 3 (S02, S11, S13) | 1 (S07) | 0 | 114 | 0,75 с | 1,18 с | 1,28 с |
| 2 | 11 | 3 (S02, S11, S13) | 1 (S07) | 0 | 114 | 0,73 с | 1,20 с | 1,23 с |

Ошибок tools 4 на прогон — это и есть три known (у S11 их две). Кражи фокуса и движения курсора нет ни в одном сценарии.

## Прогрев после старта

Стенд перезапущен своим скриптом (`start-ctrader.ps1 -Restart`, вход из Credential Manager). Сразу после «ready»
12 полных снимков подряд (1320 узлов): первый — 1,10 с, затем 0,97, 0,93, 0,88, и с пятого держится 0,80–0,84 с. То
есть прогрев занимает около пяти чтений и стоит ~0,3 с на первом. На пути MCP первый snapshot (1,23–1,28 с) медленнее
медианы (1,18–1,20 с) на 3–8%. Время от запуска процесса до «ready» в этот раз не замерялось.

## Что нашёл и исправил прогон

Пробные раунды шли от 35 pass / 14 fail к 28 / 28. Причины по порядку:

- **Сценарий закрывал приложение.** `{role: window, has: Place order}` совпадает и с главным окном: в его боковой панели
  своя Place order, а в UIA окно ордера — его ребёнок, так что главное окно «имеет» всё, что есть в окне ордера.
  Уборка S26 жала крестик главного окна, открывался «Exit application», и он блокировал все следующие сценарии. Окно
  ордера теперь — `{role: window, text: "Place order - "}` (S04, S26, S30 и S04 на пути MCP). Координатор добавил
  запрет клика по `TitleBar_CloseButton_AId` без `within` (`Safety.Refusal`).
- **Клик по Trade при открытом Trade сворачивает боковую панель** (5.12). Уборка открывает Trade только из другого
  приложения, а свёрнутую панель — её переключателем.
- **Движок: элемент, обрезанный свернувшимся предком, был «видим».** Свёрнутая панель (39 px) оставляет содержимому
  полные границы, клик уходил в график. Теперь элемент, чей центр вне пересечения границ предков-контейнеров, offscreen
  (факт `win.wpf.clipped-by-ancestor`; вкладки, меню и combobox не режут — их дети страницы и выпадающие списки).
- **Клавиши уходили в график.** Промах клика отправлял горячие клавиши графика, и менялся его период. `Keys.ClickToFocus`
  шлёт клавиши только после того, как текстовое поле действительно получило фокус.
- **S19, S23, S24, S27, S20** — сценарии поправлены под то, что cTrader делает на самом деле: лишний клик снимал
  выделение (S19); список символов хранит свёрнутые группы (S23); в 5.12 SetFocus отказывает вкладка Watchlists, а не
  поле поиска (S24); на Windows бюджет узлов режет обход, а не чтение UIA, и частичный снимок не быстрее полного (S27,
  факт `win.uia.budget-trims-the-walk`); после пустого поиска переиспользованные строки списка «на экране» по границам,
  и число строк ничего не говорит (S20, дополнен факт `win.wpf.collapsed-stale-bounds`).
- **Путь MCP:** S04 искал любую видимую «Place order» и падал всегда; S11 брал график на D1, пропускал его, писал pass и
  «XT-19738 исправлен». Оба исправлены. Рекордер C# писал S30 без переключателя как pass — теперь `skipped`.
- **S30 оставлял окно ордера открытым** при отказе — теперь закрывает его Escape до сообщения об ошибке.

## Открытое

- **Задача: зависает отфильтрованное чтение движка (`win.ctrader.filtered-offscreen-read-hangs`).** В некоторых
  состояниях cTrader `locator.expect` не получает ответа: `ElementFromHandleBuildCache` упирается в таймаут при любом
  бюджете («app busy»). В том же состоянии `count`, полный `snapshot` и управляемый UIA-клиент с тем же фильтром и
  свойствами отвечают меньше чем за секунду, то есть интерфейс cTrader свободен.
  Воспроизведение (cTrader 5.12.60498, профиль Pantomima):
  1. В поиск Market Watch ввести `QQZZXX7` (ничего не находится).
  2. JSON-RPC `locator.expect` с `{testId: "FinderSymbolViewSymbolName_AId"}`, `condition: "hidden"`, `timeoutMs: 30000` —
     30 с без ответа, дважды подряд.
  3. В том же состоянии `locator.count` на тот же селектор — 0,7 с, `snapshot` — 1 с.
  Встречается и в других местах: `expect text` на поле объёма в окне ордера (S30), `expect visible` на кнопке закрытия
  позиции и на списке периодов, `expect hidden` на `PositionsTab_AId` после Trade → Algo (известные S02/S13 на пути MCP).
  Следующий шаг: по одному убирать из запроса IsOffscreen, NativeWindowHandle, BoundingRectangle и сравнить с
  запросом без фильтра. Обходит его suite чтением дерева (`ReadUntil`); в этой ветке не чинится.
- **Сессия Windows.** RDP-сессия дважды отключалась по простою; при переводе на консоль cTrader разлогинился, а раунд,
  шедший в этот момент, оборвался (сохранён как `final/round-3-interrupted`: 44 pass / 11 fail, все сбои с 16:34:54).

## Стенд

XTR20220809, Windows 11 Pro, консольная сессия 2560×1440 (пробные раунды — RDP 1920×1200), consstable cTrader 5.12.60498,
профиль Pantomima, демо-счёт …460, 2 графика (EURJPY D1, GBPUSD h1). Драйвер NativeAOT с ветки
claude/project-thread-5rlw60. Раунды 1–2 на экземпляре pid 22636, раунд 3, S30 и MCP — на перезапущенном pid 11188.
