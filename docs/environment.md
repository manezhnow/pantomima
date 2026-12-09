# Окружение для разработки и проверки Pantomima E

Фаза 0 по [ADR 0006](adr/0006-target-architecture-e.md), работа (4): драйвер на macOS подписан
стабильным сертификатом, у Tart-VM есть права TCC, у UTM-VM с Windows 11 есть автологин и
интерактивная сессия. Скрипты лежат в [`scripts/env/`](../scripts/env/), одноразовые прогоны
dogfood по-прежнему в [`scripts/dogfood/`](../scripts/dogfood/).

Коротко, что ломает автоматизацию на каждой ОС и чем это закрыто:

| ОС | Что ломается | Чем закрыто | Скрипт |
| --- | --- | --- | --- |
| macOS | Грант Accessibility на ad-hoc подписанный бинарник привязан к его cdhash и слетает при любом изменении кода | Подпись одним самоподписанным сертификатом с постоянным идентификатором: TCC хранит требование «идентификатор + сертификат», а не cdhash | `macos/signing-identity.sh`, `macos/sign.sh` |
| macOS | В Tart-VM некому нажать галочку в System Settings | Запись в системную TCC.db (в образах Cirrus SIP выключен) | `macos/tcc.sh`, `macos/tart-prepare.sh` |
| macOS | На управляемых Маках и в будущих CI-парках | PPPC-профиль через MDM | `macos/pppc.sh` |
| Windows | UIA и SendInput не видят рабочий стол из ssh; после перезагрузки сессии нет; сессия блокируется | Автологин тестовой учётки, отключённые блокировки и сон, задача PantoRun в интерактивной сессии | `windows/autologon.ps1`, `windows/interactive-session.ps1`, `windows/check-session.ps1` |

## macOS: стабильная подпись драйвера

### Кому TCC даёт право

Бейк-офф ([`macos-tcc.md`](../spikes/stack-bakeoff/results/macos-tcc.md)) показал: TCC проверяет
«ответственный» процесс. Если драйвер запущен из Terminal, IDE или MCP-хоста, право нужно им, и
пересборка драйвера на него не влияет. Право на сам бинарник драйвера нужно, когда над ним нет
приложения: launchd-джоб, сервис, раннер CI, агент без GUI. Для этого случая и нужна подпись.

| Подпись бинарника | Что TCC сохраняет в гранте | После изменения кода и пересборки |
| --- | --- | --- |
| ad-hoc (по умолчанию у линкера, apphost .NET, `codesign -s -`) | `cdhash H"..."` | грант слетает |
| стабильный сертификат (`sign.sh`) | `identifier "dev.pantomima.driver" and certificate root = H"<sha1>"` (у самоподписанного корень и лист — один сертификат) | грант сохраняется |

### Один раз на первом Маке

```sh
scripts/env/macos/signing-identity.sh create
```

Скрипт создаёт ключ и самоподписанный сертификат `Pantomima Dev Signing` с EKU codeSigning на
10 лет, кладёт их в отдельную связку ключей `~/Library/Keychains/pantomima-signing.keychain-db` и
сохраняет `~/.pantomima/signing/pantomima-dev.p12`. Этот .p12 и есть идентичность: на других
Маках и в VM его импортируют (`signing-identity.sh import`), чтобы сертификат, а значит и
требование в гранте, были одни и те же везде. В git его не кладём.

Пароли связки и .p12 по умолчанию известны (`pantomima-dev`, переопределяются переменными
`PANTOMIMA_KEYCHAIN_PASSWORD` и `PANTOMIMA_SIGNING_P12_PASSWORD`). Это сознательно: сертификату
никто не доверяет как корню, он подписывает только локальные сборки, а известный пароль позволяет
подписывать по ssh и через `tart exec` без окна с запросом. Доверять сертификату в Keychain не
нужно: `codesign` подписывает по SHA-1 и недоверенным сертификатом, его просто не показывает
`security find-identity -v`.

### Каждая сборка

```sh
dotnet publish ... -r osx-arm64 -o out
scripts/env/macos/sign.sh out/pantomima-driver          # идентификатор dev.pantomima.driver
```

`sign.sh` печатает cdhash (меняется с каждым изменением кода) и требование (не меняется). Hardened
runtime не включается: dev-сборки не нотаризуются, а single-file .NET под ним требует
JIT-entitlements. Релизная подпись (Developer ID, hardened runtime, нотаризация) — отдельная
задача фазы 4 и не использует этот сертификат.

### Права в Tart-VM

Образы Cirrus Labs уже дают Accessibility, Screen Recording и PostEvent агенту `tart-guest-agent`
и `sshd`, поэтому драйвер, запущенный через `tart exec`, работает и без подписи. Подпись и грант на
сам драйвер нужны для запусков без такого родителя (launchd-джоб, тест-раннер как сервис). Для
golden-образа:

```sh
tart run <vm> &                                                    # VM должна быть запущена
scripts/env/macos/tart-prepare.sh <vm> /Users/admin/pantomima/out/pantomima-driver
```

Скрипт копирует папку `scripts/env/macos` и .p12 в VM (`~/pantomima-env`), импортирует идентичность,
подписывает драйвер и вызывает `tcc.sh grant`. `tcc.sh` пишет в системную
`/Library/Application Support/com.apple.TCC/TCC.db` ту же запись, что System Settings, для
`kTCCServiceAccessibility`, `kTCCServiceScreenCapture` и `kTCCServicePostEvent`, с требованием
подписи в `csreq`. Клиент с путём (`/…`) сопоставляется по пути, bundle id — по bundle id. Нужны
sudo и выключенный SIP; при включённом SIP скрипт отказывается и предлагает PPPC.

Дальше в этой VM каждую новую сборку драйвера по тому же пути достаточно подписать `sign.sh`.

### PPPC-профиль

```sh
scripts/env/macos/pppc.sh out/pantomima-driver pantomima-driver.mobileconfig /usr/local/bin/pantomima-driver
```

Профиль разрешает Accessibility и PostEvent, а для Screen Recording ставит
`AllowStandardUserToSetSystemService`: разрешить запись экрана профилем Apple не даёт. macOS
применяет PPPC только из MDM (user-approved или ADE); профиль, поставленный руками, отклоняется.
Поэтому для Tart используется `tcc.sh`, а профиль — для управляемых Маков и будущего CI-парка.

### Проверка

```sh
scripts/env/macos/verify-rebuild.sh [base-vm]     # по умолчанию pantomima-dogfood-base
```

Одноразовый клон VM; внутри `vm-verify.sh` ставит .NET 10 SDK (если нет), собирает пробу
[`probe/`](../scripts/env/macos/probe/) (.NET 10, single-file и NativeAOT), кладёт её по
фиксированному пути и запускает как отдельный launchd-джоб, чтобы TCC судил саму пробу. Проба
печатает `AXIsProcessTrusted`, код ошибки чтения `AXRole` у Finder, `CGPreflightPostEventAccess` и
`CGPreflightScreenCaptureAccess`. Шаги для каждого варианта сборки:

1. сборка A подписана, гранта нет: доступа нет;
2. грант на путь с требованием подписи: доступ есть;
3. код изменён, пересобран, переподписан (cdhash другой, требование то же): доступ есть;
4. контроль: пересборка подписана ad-hoc: доступа нет;
5. та же сборка переподписана сертификатом: доступ снова есть.

Если на хосте есть `~/.pantomima/signing/pantomima-dev.p12`, проверка использует его, иначе VM
делает одноразовую идентичность. Результаты: `./env-verify-macos/env-verify/result.json`.

## Windows 11 в UTM: автологин и интерактивная сессия

UI Automation и SendInput работают только в интерактивной сессии с разблокированным рабочим
столом. У `sshd` своя неинтерактивная сессия без рабочего стола: из неё UIA не видит окон. Поэтому
в VM нужны три вещи:

1. **Автологин** тестовой учётки `pantomima`, чтобы после каждой загрузки была сессия на консоли.
   Свежая установка из [`Autounattend.xml`](../scripts/dogfood/utm-windows/Autounattend.xml) уже
   так делает; для существующей VM — `autologon.ps1` (снимает счётчик `AutoLogonCount`, который
   оставляет `<LogonCount>`, и выключает «вход только через Windows Hello», при котором Windows 11
   игнорирует автологин). Пароль лежит в реестре открытым текстом: годится только для одноразовой
   учётки в VM.
2. **Сессия не блокируется**: `interactive-session.ps1` выключает сон, гибернацию, гашение экрана,
   экран блокировки, заставку, блокировку по простою, Win+L, динамическую блокировку и вход после
   пробуждения. Заблокированная сессия переключает input desktop на `Winlogon`, и UIA с SendInput
   перестают работать.
3. **Команды идут в интерактивную сессию**: задача планировщика `PantoRun` (`/IT /RL HIGHEST`)
   запускает `C:\pantomima-run\run.cmd` в сессии вошедшего пользователя с повышенными правами
   (UIPI не пускает ввод в процесс с более высоким уровнем целостности, поэтому драйвер
   запускается с высоким). С хоста её вызывает
   [`win-run.sh`](../scripts/dogfood/utm-windows/win-run.sh). Консоль скрыта (`conhost --headless`),
   иначе окно cmd забирает фокус и клавиатуру.

Применить к golden-VM (`pantomima-win-base`) по ssh от администратора:

```powershell
$env:PANTOMIMA_VM_PASSWORD = '<пароль учётки pantomima>'
& C:\pantomima-env\autologon.ps1
& C:\pantomima-env\interactive-session.ps1
```

`check-session.ps1` печатает одну JSON-строку и возвращает 0, когда процесс может автоматизировать
рабочий стол: сессия консольная и не нулевая, input desktop `Default`, в сессии запущен explorer,
UIA видит окна верхнего уровня. Заодно показывает уровень целостности и настройки автологина.

### Проверка

```sh
scripts/env/windows/verify.sh [base-vm]     # по умолчанию pantomima-win-base
```

Одноразовый клон; кладёт скрипты в `C:\pantomima-env`, применяет `interactive-session.ps1` (и
`autologon.ps1`, если задан `PANTOMIMA_VM_PASSWORD`), затем:

1. `check-session.ps1` по ssh: ожидается `ready=false` (так и должно быть, это причина PantoRun);
2. через PantoRun: `ready=true`;
3. `Restart-Computer`, ожидание автологина, снова через PantoRun: `ready=true`.

Использует тот же lock, что `scripts/dogfood/utm-windows/run.sh`, поэтому не пересекается с прогоном
dogfood. Результаты: `./env-verify-windows/result.txt`.

## Результаты проверки

9 декабря 2026, Мак Романа (хост macOS 27.3), все шаги PASS.

**macOS**, клон `pantomima-dogfood-base`: macOS 26.6.2, SIP выключен, .NET SDK 10.0.405, одноразовая
идентичность, созданная в VM.

| Шаг | single-file | NativeAOT |
| --- | --- | --- |
| 1. подписана, гранта нет | нет доступа | нет доступа |
| 2. грант на путь + требование | доступ | доступ |
| 3. код изменён, пересобран, переподписан | доступ (cdhash `28267565…` → `9c7c27d4…`) | доступ (cdhash `cd5aec2a…` → `c4404a08…`) |
| 4. контроль: ad-hoc | нет доступа | нет доступа |
| 5. переподписана сертификатом | доступ | доступ |

«Доступ» значит `AXIsProcessTrusted`, `CGPreflightPostEventAccess` и `CGPreflightScreenCaptureAccess`
вернули true и чтение `AXRole` у Finder дало 0; «нет доступа» — все три false и `-25211`
(`kAXErrorAPIDisabled`). Требование подписанных сборок на всех шагах одно:
`identifier "dev.pantomima.driver" and certificate root = H"…"`; у ad-hoc — `cdhash H"…"`.
`codesign` подписывает недоверенным самоподписанным сертификатом без ошибок, TCC такое требование
принимает. NativeAOT для osx-arm64 собирается и ведёт себя так же, как single-file.

**Windows**, клон `pantomima-win-base` (автологин уже был в базе):

| Шаг | ready | Сессия | input desktop | UIA, окон верхнего уровня |
| --- | --- | --- | --- | --- |
| 1. по ssh | false | 0 (консоль 1) | нет | 0 |
| 2. через PantoRun после загрузки | true | 1 | `Default` | 2 |
| 3. через PantoRun после перезагрузки | true | 1 | `Default` | 2 |

Уровень целостности во всех случаях высокий. Прогон занял 96 с; после перезагрузки рабочий стол
появился через 5 с после sshd. В базе остался `AutoLogonCount` от `<LogonCount>` из Autounattend
(9999996 и уменьшается на 1 за вход): запаса хватит надолго, а `autologon.ps1`, применённый к базе,
убирает счётчик совсем.
