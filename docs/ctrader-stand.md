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

Выбрать счёт аргументом можно только вместе с логином и паролем cTID (`tt.account` работает лишь с `tt.ctidlogin` и
`tt.ctidpassword`, `TestToolsCredentialsProvider.cs`). cTrader.UITests так и делают: на каждый прогон создают новый
cTID и демо-счёт через внутренний API Spotware. Нам это не нужно, пока профиль помнит счёт.

## Первая настройка стенда (один раз на машину)

1. `[Environment]::SetEnvironmentVariable('ctrader-test-tools','1','User')`, перелогиниться или перезапустить оболочку.
2. `powershell -File clients/dotnet-e/tests/Pantomima.Client.CTrader/start-ctrader.ps1 -Build consstable`.
3. В окне «Pantomima - …» один раз войти в cTID и выбрать в селекторе счёта демо-счёт стенда. Дальше профиль
   входит сам и открывается на нём. Пароль вводит человек; скрипты и агенты его не вводят.
4. `[Environment]::SetEnvironmentVariable('PANTOMIMA_CTRADER_ACCOUNT','<номер или прозвище>','User')`.
5. `pwsh clients/dotnet-e/tests/Pantomima.Client.CTrader/run.ps1` — сам найдёт или поднимет экземпляр стенда.

## Стенды

| Машина | Сборка | Профиль | Счёт |
| --- | --- | --- | --- |
| XTR20220809 | consstable 5.12.60498 | Pantomima | демо Consstable …460, без облачных cBot |
| Tart-VM macOS (фаза 4) | — | — | нужен демо-счёт; правило то же, id селектора на macOS сверить |
