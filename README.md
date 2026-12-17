# IncludeRulesScript

Детерминированный рефакторинг `#include`-директив в C++ проекте `ternuniverseservice` по
правилу `IncludeRules.md` (6 групп, абсолютные пути от корня, сортировка, идемпотентность).

Написан на C# / .NET 8. Запуск — из любой Unix-оболочки (в т.ч. WSL).

## Что делает

Для каждого `.h/.hpp/.hxx/.cpp/.cxx/.cc` в `Universe/`:

1. Парсит верхний блок include-директив.
2. Разрешает относительные пути (`../`, bare names) в абсолютные от корня репозитория.
3. Классифицирует по 6 группам.
4. Сортирует лексикографически внутри группы.
5. Удаляет дубликаты и старые разделители.
6. Собирает блок заново с комментариями-разделителями.

Идемпотентен: повторный прогон по уже нормализованному файлу ничего не меняет.

## Структура репозитория

```
IncludeRulesScript/
├── IncludeRulesScript/              # исходники C#
│   └── IncludeRulesScript.csproj    # net8.0
├── inc_all.sh                       # массовый прогон по всему Universe/
├── IncludeRules.md                  # правило (эталон для ревью и AI-агентов)
└── README.md
```

## Требования

- .NET SDK 8.0 (или новее). Проверить: `dotnet --list-sdks`.
- Если SDK нет — установить одной командой (Linux/WSL):

  ```bash
  curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0
  export PATH="$HOME/.dotnet:$PATH"
  ```

  или через пакетный менеджер Astra/Ubuntu: `sudo apt install dotnet-sdk-8.0`.

## Сборка

```bash
git clone https://github.com/Shm-Alex/IncludeRulesScript.git
cd IncludeRulesScript
dotnet build -c Release IncludeRulesScript/IncludeRulesScript.csproj
```

Бинарник появится в
`IncludeRulesScript/bin/Release/net8.0/IncludeRulesScript.dll`.

## Использование — один файл

```bash
dotnet IncludeRulesScript/bin/Release/net8.0/IncludeRulesScript.dll \
  -prj /path/to/ternuniverseservice/Universe/Universe.pro \
  -fix /path/to/ternuniverseservice/Universe/includes/SLCore/SLGraph.h
```

Флаг `-apply` — применить изменения; без него скрипт показывает план (dry-run).

## Использование — массовый прогон

Скрипт `inc_all.sh` проходит по **всем** файлам `Universe/` (кроме
`generated/`, `build/`, `moc_*`, `ui_*`, `qrc_*`) и применяет фиксер:

```bash
# из любого места внутри проекта
./inc_all.sh

# или явно
REPO=/path/to/ternuniverseservice ./inc_all.sh
```

Опции:

| Флаг / env | Назначение |
|---|---|
| `--dry-run` | показать изменения, не писать файлы |
| `--allow-dirty` | пропустить проверку чистоты `git status` |
| `--repo=<path>` | корень проекта (иначе автопоиск) |
| `--dll=<path>` | путь к собранной dll (иначе автопоиск) |
| `REPO=...`, `SCRIPT_DLL=...` | то же через env |

Скрипт:

1. Проверяет, что рабочее дерево git чистое (без `--allow-dirty`).
2. Собирает список файлов в `/tmp/inc_all_files.txt`.
3. Для каждого файла запускает фиксер и логирует вывод в `/tmp/inc_all.log`.
4. Кладёт в `/tmp/inc_changed.txt` реально изменённые файлы (список для будущего коммита).
5. Кладёт в `/tmp/inc_skipped.txt` файлы, которые фиксер не смог обработать
   (неразрешённые пути, `#ifdef` внутри блока include и т.п.) — их правят руками.
6. Если есть `/tmp/tu-build/Universe` — запускает `make` для проверки, что компиляция
   не сломалась. `collect2`/`undefined reference` на `jsonConverter::*`/`ovl::*` —
   известный prebuilt, не блокер.

## Правило — 6 групп include

Порядок и разделители (фиксированы в `IncludeRules.md`):

| # | Группа | Разделитель |
|---|---|---|
| 1 | Свой header (только `.cpp`) | `/**Свой header**/` |
| 2 | Headers проекта (`Universe/`) | `/**Headers проекта**/` |
| 3 | Общие модули (`Common/`, `CommonGroup/`, `Base/`) | `/**Общие модули**/` |
| 4 | Vendored third-party (`Libraries/`) | `/**Vendored third-party**/` |
| 5 | Generated Headers (ANTLR) | `/**Generated Headers**/` |
| 6 | Системные и установленные библиотеки (`<...>`) | `/**Системные и установленные библиотеки**/` |

Группы 4 и 5 смежные: `Libraries/ThirdParty/ParsingTools/ParsingTools.h` — мост
системных зависимостей для ANTLR-заголовков. Системные — всегда последними: это
превращает компиляцию проекта в естественный тест **самодостаточности** заголовков
(любой проектный `.h`, полагающийся на транзитивный `<QString>`, не скомпилируется).

## Интеграция с AI-агентом (Cline)

Агент читает `IncludeRules.md` как контракт и вызывает этот скрипт для физической
нормализации. Идемпотентность позволяет запускать его повторно без риска: «соответствует
правилу» ⇔ «apply не изменил файл».

Правила, которые остаются **вне** этого скрипта (их агент применяет вручную или
отдельными фиксерами):

- самодостаточность заголовка (добавление недостающих `#include`) — проверяется
  финальной сборкой;
- `#pragma once` вместо `#ifndef`-guards;
- запрет `using namespace` и глобальных `using N::x;` в `.h`;
- архитектурные правила (SOLID, pImpl, узкие интерфейсы и т.п.).

## Ограничения и поведение при пропуске

Фиксер **не трогает** файл, если:

- в верхнем блоке есть `#ifdef`/`#ifndef`/другой препроцессор, кроме `#include`;
- многострочный `#include` с `\`;
- путь не удалось разрешить ни одним из способов (rooted, local, INCLUDEPATH из `.pro`,
  суффикс по имени).

Такие файлы попадают в `/tmp/inc_skipped.txt` — их правят руками. Это защита от
поломок: лучше пропустить, чем испортить файл с условной компиляцией.

## Лицензия

Внутренний инструмент проекта. Использование — на свой страх и риск; перед массовым
прогоном всегда коммить текущее состояние, чтобы иметь лёгкий откат.
