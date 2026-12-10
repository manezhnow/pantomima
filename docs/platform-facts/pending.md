# Факты, чей тест ещё не написан

Правило 10 ADR 0006 в обе стороны: у каждого факта из [`windows.md`](windows.md), [`macos.md`](macos.md) и
[`common.md`](common.md) есть тест с `[Fact("<id>")]`, а у каждого `[Fact]` есть факт. Проверяет
`tests/Pantomima.ArchTests/FactTests.cs` на каждом PR.

Здесь перечислены факты, предмет которых в E ещё не появился: нет порта, возможности или стенда, на котором
поведение можно проверить. Факт из этого списка без теста CI пропускает; факт, которого здесь нет и у которого
нет теста, ломает CI. Строка уходит отсюда в том же PR, где появляется тест: факт, у которого есть тест и
который всё ещё числится здесь, тоже ломает CI. Новые строки сюда не добавляются без причины в колонке «Чего
нет»; новый факт приходит вместе с тестом (см. [README](README.md#как-пополнять)).

Формат строки: `| id или префикс.* | чего нет | кто и когда |`. Префикс со звёздочкой покрывает все факты с
этим началом и уходит целиком, когда начинается фаза.

| Факт | Чего нет | Кто и когда |
| --- | --- | --- |
| mac.tcc.responsible-process | Стенда без права Accessibility: на macos-latest право у раннера уже есть | гейт на Tart-VM |
| mac.tcc.cdhash | Подписанной сборки драйвера, профиля PPPC и сброса TCC: на CI-раннере TCC не управляется | гейт на Tart-VM |
| mac.input.event-processed | Клавиатурного ввода на macOS | Фаза 4, ввод macOS |
| mac.input.event-flags | Клавиатурного ввода на macOS | Фаза 4, ввод macOS |
| mac.input.layout | Клавиатурного ввода на macOS | Фаза 4, ввод macOS |
| mac.menu.click-after-key | Клавиатурного ввода и ввода указателем на macOS | Фаза 4, ввод macOS |
| mac.ax.roots-all-apps | Фикстуры зависшего соседнего приложения: на CI-раннере нет управляемого второго GUI-приложения | гейт на Tart-VM |
| mac.ax.focused-application | Способа вызвать -25204 у AXFocusedApplication: нужно зависшее переднее приложение (запасной путь есть: `MacPlatform.FrontApp`) | гейт на Tart-VM |
| mac.ax.manual-accessibility | Electron-приложения | гейт на Tart-VM |
| mac.ax.windows-without-tree | Окна сцены на другом Space: на CI-раннере Spaces не управляются | гейт на Tart-VM |
| mac.ax.webview-partial-text | WKWebView с редактором (cTrader, dogfood) | гейт на Tart-VM |
| mac.menu.bar-on-app | Корня строки меню приложения в `Roots` | Фаза 4, AX-адаптер |
| mac.menu.layer-101 | Контекстного меню на сцене и проверки готовности по слою 101 | Фаза 4, AX-адаптер |
| mac.menu.options-only-open | `selectOption` в протоколе E | Фаза 4, AX-адаптер |
| mac.process.open-a | Запуска через LaunchServices в `MacProcesses` | Фаза 4, ввод и процессы macOS |
| mac.process.launch-gui-context | Запуска через LaunchServices в `MacProcesses` | Фаза 4, ввод и процессы macOS |
| win.input.typing-pacing | Клавиатурного ввода и лога ввода в тестах | Фаза 2, клавиатура |
| win.input.extended-keys | Клавиатурного ввода | Фаза 2, клавиатура |
| win.session.uipi | Клавиатурного ввода; стенда с повышенными правами | Фаза 2, клавиатура |
| win.input.double-click-merge | Ввода указателем (`IPointerInput`) | Фаза 2, чтения и действия UIA |
| win.uia.subtree-e-fail | Запасного пути чтения и отрицательного кэша | Фаза 2, чтения и действия UIA |
| win.uia.offscreen-win32-rows | Замера экономии `contentUnread` на Win32-списке: в сцене его нет, мерить на 7-Zip в dogfood | Бэклог, dogfood |
| common.actionability | Hit-test, проверки фокуса и правила 16 | Фаза 2, чтения и действия UIA |
| win.window.owned-dialogs | Корней из owned-окон и модального диалога в сцене | Фаза 2, чтения и действия UIA |
| win.window.popup-classes | Корней из всплывающих окон и контекстного меню в сцене | Фаза 2, чтения и действия UIA |
| win.window.wm-close | Закрытия через `WM_CLOSE` под захватом мыши | Фаза 2, процессы |
| common.app-output | Захвата stdout и stderr приложения | Фаза 2, процессы |
| win.session.interactive | Проверки сессии при старте драйвера (`hello`) | Фаза 2, без владельца |
| win.uia.events-cost | Порта событий (`IChanges`) | Фаза 2, без владельца |
| common.wait.notifications-first | Порта событий (`IChanges`) | Фаза 2, без владельца |
| common.text-vs-name | Селекторов по тексту (`hasText`, `getByText`) | Фаза 2, без владельца |
| win.ctrader.history-grid-no-peer | cTrader на раннере CI: проверяет проба сценариев cTrader на машине с cTrader | Сценарии cTrader, вручную |
| win.ctrader.allowautomation | cTrader на раннере CI: проверяют `run.ps1` и сценарии S03, S09, S14 на машине с cTrader | Сценарии cTrader, вручную |
| win.webview2.uia | WebView2-окна в сцене; проверяет dogfood | Фаза 2, dogfood |
| common.snapshot-cap | Снимка для MCP | Фаза 3 |
| win.uia.budget-trims-the-walk | Теста в CI: замерено только на cTrader (S27); на WPF-сцене дерево мелкое, разница полного и частичного чтения тонет в шуме раннера. Тест-кандидат — счётчик межпроцессных вызовов в `AdapterFactTests` для `snapshot` с `depth` | бэклог, задача про частичное чтение |
| win.ctrader.filtered-offscreen-read-hangs | Стенда в CI: воспроизводится только на cTrader 5.12 после пустого поиска Market Watch, причина в адаптере не найдена | бэклог, разбор зависания чтения |
