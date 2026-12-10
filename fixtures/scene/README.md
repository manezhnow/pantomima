# Сцена фикстур Pantomima E

Одна сцена, на которой проверяется каждая платформа E (ADR 0006, фаза 0, работа 5). Спека
[`scene.json`](scene.json) задаёт экраны и элементы: test id, роль из словаря ADR 0008 и доступное имя.
Реализации показывают ровно эти элементы, поэтому один и тот же тест E с одними селекторами идёт
на Windows и на macOS.

| Реализация | Где | Экраны | ОС и API доступности |
| --- | --- | --- | --- |
| WPF | [`wpf/`](wpf) | form, rows, faults, effects | Windows, UIA |
| AppKit (.NET for macOS) | [`macos/`](macos) | form, rows, faults, effects, list, quirks | macOS, AX |
| Avalonia | [`avalonia/`](avalonia) | form | Windows (UIA) и macOS (AX) |

Avalonia реализует один экран: это тулкит графиков cTrader, и сцене достаточно показать, что его
провайдеры дают те же роли и имена.

## Запуск

```
PantomimaSceneWpf.exe --screen faults --hang-ms 3000
```

| Аргумент | По умолчанию | Что делает |
| --- | --- | --- |
| `--screen <id>` | `form` | Какой экран открыть. Каждый экран — своё окно `Pantomima Scene: <id>`, поэтому чтение одного экрана не обходит другие. |
| `--hang-ms <n>` | 5000 | На сколько кнопка `hang` блокирует UI-поток. |
| `--slow-ms <n>` | 1000 | Сколько длится каждое чтение доступности кнопки `slow`. |
| `--overlay-delay-ms <n>` | 500 | Через сколько после `show-overlay` появляется окно поверх цели. |
| `--layout <id>` | `ru` | Какую раскладку включает `switch-layout`: `ru`, `us`, `fr`, `de`, либо KLID на Windows (`00000419`) или id источника ввода на macOS (`com.apple.keylayout.Russian`). |

Сборка: `dotnet build fixtures/scene/wpf -c Release` (собирается на любой ОС, запускается на Windows),
`dotnet build fixtures/scene/avalonia -c Release`, `dotnet build fixtures/scene/macos -c Release`
(только на macOS, нужен `dotnet workload install macos`).

## Экраны

**form.** Обычная форма: поле, кнопки (одна выключена, одна включается через 800 мс после запуска,
для автоожидания), чекбокс, выпадающий список, слайдер и строка статуса. Каждое действие пишет
в `status` одну и ту же строку на всех реализациях (`Saved: …`, `Size: Medium`, `Word wrap: on`).

**rows.** Таблица `rows` на 10 000 строк в одну колонку с заголовком `Row`, ячейка строки n — `Row {n:D5}`. Таблица
виртуализована, как в реальных приложениях: на WPF это `DataGrid` с виртуализацией строк, на AppKit
view-based `NSTableView`, который создаёт ячейки только для видимых строк. Это сцена для бюджета
перфа (правило 11 ADR 0006: `count` и `snapshot`).

**list.** Только AppKit: таблица `list` на 100 строк в одну колонку **без заголовка**, так AppKit-приложения
рисуют простой список. Её строки в AX — `listitem`, а строки `rows` с заголовком — `row`
(факт `mac.role.listitem` в [`docs/platform-facts/macos.md`](../../docs/platform-facts/macos.md)).

**effects.** Список `picker` с пунктами `pick-alpha` и `pick-beta`: семантический выбор (UIA Select,
AX-запись `AXSelected`) отвечает успехом и ничего не выбирает, выбирает только клик левой кнопкой
(статус `Picked: <имя>`). На AppKit это `AXList` с детьми `AXGroup`: роль `listitem` им даёт родитель.

**quirks.** Только AppKit: поведения AX из фактов `docs/platform-facts/macos.md`. Кнопки `open-sheet` и
`open-modal` открывают лист и модальное окно (AXPress, который их открыл, отвечает -25204/-25205);
`silent` — кнопка, у которой AXPress отвечает успехом и ничего не делает (действует только клик);
`filter` пишет в статус каждое изменение текста, о котором сообщает поле; две кнопки с одним test id
`twin`; `open-menu` после ответа на нажатие открывает всплывающее меню с пунктами Mark A и Mark B (AXMenu
приложения, окно слоя 101); таблица `churn` из 30 строк, где каждые 20 мс первая строка уходит, а в конце
появляется новая. В строке меню сцены (на всех экранах AppKit) есть меню Marks, его пункт Mark window дописывает
« (marked)» к заголовку окна.

**faults.** Инъекция сбоев:

| Сбой | Элемент | Что происходит | Для какого правила ADR 0006 |
| --- | --- | --- | --- |
| Зависание | `hang` | Нажатие блокирует UI-поток на `--hang-ms`, потом статус `Hung for <n> ms` | 21: дедлайн вызова доходит до платформы |
| Медленная доступность | `slow` | Каждое чтение имени и рамки (и на WPF состояний) кнопки занимает `--slow-ms`; задержка идёт на UI-потоке, как в занятом приложении | 21, кэш чтений |
| Окно поверх цели | `show-overlay`, `overlay-target` | Через `--overlay-delay-ms` поверх `overlay-target` встаёт окно `Pantomima Scene: overlay` (всегда сверху, без рамки, не забирает фокус) с кнопкой `overlay-close` | 16: действие по перекрытой цели — ошибка |
| Смена раскладки | `switch-layout` | Включает раскладку `--layout` для приложения (Windows: `LoadKeyboardLayout` с `KLF_ACTIVATE`; macOS: `TISSelectInputSource`, это меняет источник ввода системы); статус `Layout: <id>` или `Layout failed: <причина>` | 17: сочетания не зависят от раскладки |
| Лог ввода | `input-log`, `input-target`, `clear-log` | Окно записывает каждое полученное событие ввода, до того как его увидит контрол | 16, 17, 22: что на самом деле дошло до приложения |

Формат `input-log`: одна строка на событие.

```
key-down vk:0x41               Windows: виртуальная клавиша
key-down kc:0x00 mods:ctrl     macOS: key code; mods из ctrl, shift, alt, meta
key-up vk:0x41
text ф                         введённый текст; \n, \t, \\ и \uXXXX для управляющих символов
mouse-down left 120,48         кнопка и точка в точках (DIP) от левого верхнего угла содержимого окна
mouse-up left 120,48
wheel 0,-120                   dx,dy: на Windows delta колеса, на macOS scrollingDelta
```

Окно без рамки WPF без явного `AutomationProperties.Name` получает в UIA имя своего содержимого
(`Close overlay`), а не заголовок; поэтому оверлей на WPF называет себя явно. Кандидат в
`docs/platform-facts/windows.md`.

Коды клавиш платформенные: сравнивать их между ОС — работа адаптера E, а не сцены.

## Тест паритета

[`.github/workflows/scene.yml`](../../.github/workflows/scene.yml) запускает каждую реализацию на каждом
её экране, читает дерево доступности ОС и сравнивает со спекой:

- [`parity/uia-dump`](parity/uia-dump) (Windows, управляемый UIA-клиент .NET) и
  [`parity/ax-dump.swift`](parity/ax-dump.swift) (macOS, Accessibility API) пишут JSON: каждый элемент
  с test id, его нативную роль и сырые атрибуты имени. На экране faults они ещё и проверяют сами сбои
  (`--probe`): чтение `slow` действительно медленное, нажатие A доходит до лога как `text a`, а после
  `switch-layout` на русскую раскладку как `text ф`, окно поверх закрывает центр цели, чтение во время
  `hang` ждёт.
- [`parity/check.py`](parity/check.py) переводит нативные роли в словарь ADR 0008 и считает имя так же,
  как D (UIA: `Name`; AX: `AXTitle`, иначе `AXDescription`, иначе `AXValue` у статического текста), и
  сравнивает. Лишние test id не ошибка (шаблоны WPF и Avalonia добавляют свои), а пропущенный,
  повторённый, с другой ролью, именем или состоянием — ошибка. Нет дампа экрана или провалена проба —
  тоже ошибка: тест без платформы не зелёный (правило 13).

Локально на любой ОС: `python3 fixtures/scene/parity/check.py lint` и
`python3 -m unittest discover -s fixtures/scene/parity`.

## Как менять сцену

Сначала `scene.json`, потом все реализации, которые показывают этот экран, в том же PR. Тест паритета
падает на реализации, которая отстала. Роль из вне словаря ADR 0008 не проходит `check.py lint`.
Это код фикстур, а не E: здесь можно `Thread.Sleep` и P/Invoke, правила колец E сюда не относятся.
