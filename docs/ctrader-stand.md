# Стенд cTrader: счёт, профиль, предохранитель

Как сценарии cTrader (C#-сьют [`Pantomima.Client.CTrader`](../clients/dotnet-e/tests/Pantomima.Client.CTrader/README.md)
и MCP-скрипт [`scripts/e/ctrader-mcp-gate.py`](../scripts/e/ctrader-mcp-gate.py)) выбирают счёт и почему не могут
оказаться на Live. Факты о cTrader взяты из исходников 5.12 (`origin/desktop/5.12`), пути ниже.

## Какие проблемы со счётом были

| # | Проблема | Где всплыла | Чем закрыто |
| --- | --- | --- | --- |
| 1 | cTrader на стенде был открыт на **Live**-счёте; пробы останавливались, счёт переключали руками и возвращали назад | проба Algo, 9 дек. ([algo-visibility.md](probes/algo-visibility.md)) | у стенда свой профиль cTrader со своим последним счётом; сьют отказывается работать не на закреплённом демо |
| 2 | Проверка «Demo» была только в начале прогона; счёт мог смениться посреди прогона (человек, переподключение, клик по селектору счёта) | сьют фаз 2–3 | перепроверка перед кликом или клавишей, если прошлой больше 20 с; селектор счёта под запретом |
| 3 | Любой демо-счёт считался годным. На одном демо торговал облачный cBot Martingale, его позиции меняли сетку под сценариями | гейт фазы 2 | стенд закреплён за одним демо-счётом (`PANTOMIMA_CTRADER_ACCOUNT`), чужой демо — отказ |
| 4 | В режиме автотестов тип счёта читается как «Demo • », строгое сравнение с «Demo» падало | гейт фазы 3 | общий разбор: текст до «•»; «Free», пусто, разные копии — отказ |
| 5 | Сьют требовал «ровно один процесс cTrader» и цеплялся к тому cTrader, в котором работает человек | run.ps1 | `start-ctrader.ps1` поднимает отдельный экземпляр с профилем Pantomima; сьют берёт его, а не угадывает |
| 6 | Сценарии меняют тему, периоды, вкладки; облачный workspace синхронизирует это в cTrader человека | — | `useLocalWorkspace=true` у экземпляра стенда |
| 7 | S07 нужна открытая позиция, на счёте её может не быть | гейт фазы 2 | сценарий даёт inconclusive; позицию открывает и закрывает только отдельная категория с торговлей (тред сценариев), перед ордером `Safety.RequireDemoAsync(TimeSpan.Zero)` |
| 8 | Dev-сборка 5.10.22 показывает в окне URL с authToken и номером счёта | проба Algo | стенд на consstable 5.12, где этого нет; дампы `uia-dump.cs` маскируют токены; номер счёта в отчётах и отказах маскируется до 3 цифр |
| 10 | На окружении consstable сессия cTID быстро истекает: профиль стенда после перезапуска открывался окном входа, и прогон ждал, пока Роман войдёт руками | 10 дек., после переезда на профиль | вход test tools: `start-ctrader.ps1` передаёт `tt.ctidlogin`, `tt.ctidpassword` и `tt.account` из Windows Credential Manager стенда; `run.ps1 -Restart` перезапускает экземпляр стенда |
| 9 | Без `allowautomation=true` и `ctrader-test-tools=1` cTrader не строит свои automation peer | гейт фазы 2 | `start-ctrader.ps1` запускает с аргументом и требует переменную; `run.ps1` проверяет аргумент |

## Правило счёта

Перед первым кликом и затем не реже раза в 20 с во время действий сьют читает селектор счёта справа вверху и
продолжает, только если:

- `CTraderAccountTypeTextBlock_AId` во всех копиях дерева даёт «Demo» (текст до «•»). У cTrader всего два типа,
  `EnvironmentType.Demo` и `Live` (`Common.Domain/Account/EnvironmentType.cs`), текст не локализуется. «Free»
  (`DisplayAccountAsFree`) и пустая строка — отказ;
- `CTraderAccountNumberTextBlock_AId` совпадает с закреплённым `PANTOMIMA_CTRADER_ACCOUNT` (пробелы не важны). Поле
  показывает прозвище счёта, если оно задано, иначе номер; тогда пин — это прозвище. Если в настройках приватности
  показ номера выключен, поле пустое, и это отказ.

Отказ разоружает сьют: ни одного клика и клавиши до конца прогона. Клик или ввод в селектор счёта запрещён всегда
(`Safety.AccountControls`): его список содержит все счета логина, Live тоже. Код: `AccountGuard`
([Account.cs](../clients/dotnet-e/tests/Pantomima.Client.CTrader/Account.cs)), то же правило в Python —
[`scripts/e/ctrader_account.py`](../scripts/e/ctrader_account.py). Тесты правила идут в CI без cTrader.

Код, который торгует на демо (только отдельная категория, включаемая своей переменной), вызывает
`Safety.RequireDemoAsync(TimeSpan.Zero)` прямо перед ордером: свежий снимок, без кэша.

## Профиль стенда

`start-ctrader.ps1` запускает ещё один экземпляр той же установки:

```
cTrader.exe allowautomation=true /startup-profile=50616E746F6D696D61 useLocalWorkspace=true
```

- `/startup-profile=<hex UTF-8 имени>` (`StartupArgumentKeys.cs`) даёт свой файл
  `%APPDATA%\Spotware\Settings\<hash сборки>\Pantomima.ctr201` рядом с `Default.ctr201`. В нём свой последний счёт
  (`FrontendLastLoggedUserMemento`) и свой workspace. Окно называется «Pantomima - …». Ключ читает `ArgumentsParser`
  только с префиксом `/`, `-` или `--`: без него профиль молча остаётся Default. Регистр hex не важен.
- Последний вход cTID тоже хранится в файле профиля (`StartupAuthenticationService.CanConnectWithLastLoggedInUser`),
  поэтому новый профиль открывается окном «Log in». Войти в cTID в нём нужно один раз руками; дальше профиль
  входит сам и открывается на своём последнем счёте.
- Несколько экземпляров разрешены, пока `StartupMode` в `HKCU\Software\Spotware\cTrader` не равен Single.
- Корень папок данных у cTrader не переопределяется: всё строится от `SpecialFolder`. Профиль — единственная
  изоляция без отдельной учётки Windows.

## Вход без человека

Профиль кэширует токен cTID и токены торговых счетов (`CIdLoginMemento`, `CidTraderAccountsMemento` в `.ctr201`). На
consstable токен счёта живёт меньше 2,5 ч (4 мин проходят, 2 ч 36 мин уже нет). При старте cTrader подставляет кэшированный
токен счёта до того, как cTID пришлёт свежий список; сервер отвечает `RET_TOKEN_EXPIRED`, cTrader перебирает счета,
`AutoAuthenticationErrorMonitor` вызывает выход из cTID и стирает уже и токен cTID (лог 10 дек., 12:12 UTC). Итог: любой
простой стенда дольше жизни токена счёта кончается окном входа. Поэтому стенд входит сам через test tools cTrader, как
cTrader.UITests:

```
tt.ctidlogin=<email> tt.ctidpassword=<пароль> tt.account=<PANTOMIMA_CTRADER_ACCOUNT>
```

Ключи работают только при `ctrader-test-tools=1` и только вместе: тогда cTrader на старте останавливает автоподключение,
входит по паролю и открывает счёт из `tt.account` вместо последнего (`TestToolsCredentialsProvider.cs`,
`ApplicationStartupStateStrategy.cs`, `LastLoggedLoginProvider.cs`). Вход идёт с `keepLoggedIn=false`: токены не
кэшируются, протухать на следующем старте нечему, и всё пишется только в `Pantomima.ctr201`. Неудачный вход штатно
закрывает cTrader (код выхода не особый), и `start-ctrader.ps1` сообщает об этом. Если счёта из `tt.account` у cTID нет,
cTrader молча входит в первый доступный: это ловит пин `AccountGuard`.

**Отдельный cTID.** cTrader пишет все аргументы запуска в свой лог открытым текстом (`DesktopArgumentsProvider`,
«Starting application with command line arguments»), и пароль виден в командной строке процесса. Поэтому стенду нужен свой
тестовый cTID только с демо-счётом, а не личный логин.

Логин и пароль лежат в Windows Credential Manager пользователя стенда, обобщённые учётные данные
«Pantomima cTrader stand» (DPAPI). Не в репозитории и не в переменных среды; наши скрипты маскируют `tt.ctidpassword` в
каждой показанной командной строке (`Hide-StandSecrets`). Пароль без пробелов и кавычек: `start-ctrader.ps1` передаёт его
отдельным аргументом без кавычек. Вписывает их владелец логина, не агент:

```
powershell -File clients/dotnet-e/tests/Pantomima.Client.CTrader/stand-login.ps1 -Set     # окно Windows, логин и пароль
powershell -File clients/dotnet-e/tests/Pantomima.Client.CTrader/stand-login.ps1 -Check   # есть ли, без пароля
```

Без записи в Credential Manager стенд работает по-старому: на сохранённой сессии профиля.

## Первая настройка стенда (один раз на машину)

1. `[Environment]::SetEnvironmentVariable('ctrader-test-tools','1','User')`, перелогиниться или перезапустить оболочку.
2. `[Environment]::SetEnvironmentVariable('PANTOMIMA_CTRADER_ACCOUNT','<номер счёта>','User')`: номер, не прозвище, его же
   получает `tt.account`.
3. Владелец логина: `stand-login.ps1 -Set`. Без этого шага в окне «Pantomima - …» нужно войти руками, и вход придётся
   повторять, когда сессия истечёт.
4. `powershell -File clients/dotnet-e/tests/Pantomima.Client.CTrader/run.ps1`: сам найдёт или поднимет экземпляр стенда
   (`start-ctrader.ps1`); `-Restart` перезапускает его (только экземпляр с профилем стенда), если он остался на окне входа.

## Стенды

| Машина | Сборка | Профиль | Счёт |
| --- | --- | --- | --- |
| XTR20220809 | consstable 5.12.60498 | Pantomima | демо Consstable …460, без облачных cBot |
| Tart-VM macOS (фаза 4), клон `macos-golden-gate` | cTrader for Mac 0.1.227 (`com.dev.mac.stage`) | свой профиль VM (одноразовый клон) | демо …137 («winautotests»), без открытых позиций |

## Стенд macOS (Tart-VM)

Образ `macos-golden-gate` (macOS 27.2, SIP выключен) уже содержит cTrader for Mac 0.1.227, вошедший в демо-счёт; кроме него
в образе стоят сборки consstable 5.12 и Consolidation. Сценарии работают в одноразовом клоне (`tart clone macos-golden-gate
<имя>`): всё, что они меняют (тема, период, вкладки, свёрнутая боковая панель), пропадает вместе с клоном. На хосте ничего
не ставится и не запускается: драйвер собирается и подписывается в VM, сьют идёт через `tart exec`.

Правило счёта то же, что на Windows, но читается иначе: у cTrader for Mac селектор счёта — одна группа текстов
«логин • Demo • номер • баланс • плечо» рядом с кнопкой `AccountSelectorControl_RootView`, у всех текстов описание
«Trading accounts» и свои значения (`MacAccount`, [GateScenarios.Mac.cs](../clients/dotnet-e/tests/Pantomima.Client.CTrader/GateScenarios.Mac.cs)).
Кнопка селектора под тем же запретом, что и на Windows. Пин — номер счёта (`PANTOMIMA_CTRADER_ACCOUNT=9010137` на этом образе).

Что в cTrader for Mac ведёт себя не так, как в cTrader for Windows, и как это учтено в двойниках:

| Что | Где всплыло | Как учтено |
| --- | --- | --- |
| Клик по названию или значку уже открытого приложения (Trade, Algo) сворачивает или разворачивает боковую панель, а не открывает приложение | первый прогон, 10 дек.: после «Trade» панель свернулась, и S02, S12, S13 не нашли свои элементы | `MacOpenApp` кликает приложение, только если открыто другое, и значок, только чтобы развернуть панель |
| Escape не закрывает окно ордера | разведка | S04 закрывает его кнопкой Cancel (`CreateOrders_CancelButton`), Place order не трогается |
| «Показать или скрыть левое меню» — Cmd+Shift+M (Settings → Hotkeys), а не Ctrl+Q; поле ввода с фокусом съедает сочетание | разведка | S15 сначала кликает по таблице Positions, потом жмёт Cmd+Shift+M |
| Поповер периода остаётся открытым после выбора и показывает пять колонок (Standard, Tick, Renko, Range, Heikin Ashi) с одинаковыми названиями | разведка | S11 выбирает период внутри колонки Standard и закрывает поповер кнопкой периода |
| Быстрая торговля на графике — Sell и Buy по рынку, лимитных кнопок на графике нет | разведка | S10 читает цены Sell и Buy графика и объём над ними |
| Algo нативный: у сегмента cBots есть New, «Add instance» без cBot нет | разведка | S13 проверяет, что открыт сегмент cBots и предложен New; New не нажимается |
| У сегментов Market Watch и Algo нет своих id | разведка | клик по имени внутри контрола с id (`Safety.Allow` смотрит id и у `within`) |
