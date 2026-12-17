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
## Скрипт 
```bash
cat > /tmp/apply-include-rules.sh <<'SH'
#!/bin/bash
set -e

RED='\033[0;31m'; GREEN='\033[0;32m'; YELLOW='\033[1;33m'; NC='\033[0m'

SCRIPT_DIR="/tmp/IncludeRulesScript"
REPO_URL="https://github.com/Shm-Alex/IncludeRulesScript.git"

CHANGED_LIST="/tmp/include_changed.txt"
SKIPPED_LIST="/tmp/include_skipped.txt"
LOG_FILE="/tmp/include_apply.log"
> "$CHANGED_LIST"; > "$SKIPPED_LIST"; > "$LOG_FILE"

echo "=== Автоматический рефакторинг include-директив ==="

# 1. Поиск .pro в текущей папке или ближайшей родительской (корень подпроекта)
find_pro() {
  local dir="$1"
  while [[ "$dir" != "/" ]]; do
    local pro=$(find "$dir" -maxdepth 1 -name "*.pro" -type f 2>/dev/null | head -1)
    if [[ -n "$pro" ]]; then echo "$pro"; return 0; fi
    dir="$(dirname "$dir")"
  done
  return 1
}

PRO_FILE=$(find_pro "$(pwd)")
if [[ -z "$PRO_FILE" ]]; then
  echo -e "${RED}ОШИБКА: не найден .pro в текущей папке или выше${NC}"
  exit 1
fi

SUBPROJECT_DIR="$(dirname "$PRO_FILE")"
SUBPROJECT_NAME="$(basename "$SUBPROJECT_DIR")"

# 2. Поиск корня репозитория — родитель подпроекта, где живут Universe/Report/Libraries/Common/...
find_repo_root() {
  local dir="$1"
  while [[ "$dir" != "/" ]]; do
    if [[ -d "$dir/Universe" || -d "$dir/Libraries" || -d "$dir/Common" ]]; then
      echo "$dir"; return 0
    fi
    dir="$(dirname "$dir")"
  done
  return 1
}

REPO_ROOT=$(find_repo_root "$SUBPROJECT_DIR")
if [[ -z "$REPO_ROOT" ]]; then
  echo -e "${RED}ОШИБКА: не найден корень репозитория${NC}"
  exit 1
fi

echo -e "${GREEN}Подпроект: $SUBPROJECT_NAME ($SUBPROJECT_DIR)${NC}"
echo -e "${GREEN}PRO файл:  $PRO_FILE${NC}"
echo -e "${GREEN}Корень репозитория: $REPO_ROOT${NC}"

cd "$SUBPROJECT_DIR"

# 3. Проверка чистоты git (в контексте всего репо)
cd "$REPO_ROOT"
if [[ -n "$(git status --porcelain 2>/dev/null)" ]]; then
  echo -e "${RED}ОШИБКА: рабочее дерево не чистое${NC}"
  git status --short | head -10
  exit 1
fi
echo -e "${GREEN}Рабочее дерево чистое${NC}"

# 4. Подготовка IncludeRulesScript
if [[ ! -d "$SCRIPT_DIR" ]]; then
  echo "Клонирование $REPO_URL..."
  git clone "$REPO_URL" "$SCRIPT_DIR"
else
  echo "Обновление $SCRIPT_DIR..."
  (cd "$SCRIPT_DIR" && git pull origin "$(git rev-parse --abbrev-ref HEAD)")
fi

# 5. .NET SDK 8
check_dotnet() {
  command -v dotnet &>/dev/null || return 1
  [[ -n "$(dotnet --list-sdks 2>/dev/null | grep -oE '^8\.[0-9]+' | head -1)" ]]
}
if ! check_dotnet; then
  echo -e "${YELLOW}.NET SDK 8 не найден, устанавливаю...${NC}"
  curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0
  export PATH="$HOME/.dotnet:$PATH"
  check_dotnet || { echo -e "${RED}ОШИБКА: установка .NET не удалась${NC}"; exit 1; }
fi
export PATH="$HOME/.dotnet:$PATH"

# 6. Сборка фиксера
echo "Сборка IncludeRulesScript..."
(cd "$SCRIPT_DIR" && dotnet build -c Release IncludeRulesScript/IncludeRulesScript.csproj >/dev/null)

DLL_PATH="$SCRIPT_DIR/IncludeRulesScript/bin/Release/net8.0/IncludeRulesScript.dll"

# 7. Поиск файлов в подпроекте (а не во всём репозитории)
find "$SUBPROJECT_DIR" -type f \( \
    -name '*.h' -o -name '*.hpp' -o -name '*.hxx' \
    -o -name '*.cpp' -o -name '*.cxx' -o -name '*.cc' \) \
    ! -path '*/generated/*' ! -path '*/build/*' ! -path '*/cmake-build*' \
    ! -name 'moc_*' ! -name 'ui_*' ! -name 'qrc_*' \
    | sort > /tmp/project_files.txt

TOTAL=$(wc -l < /tmp/project_files.txt)
echo -e "${GREEN}Найдено файлов в $SUBPROJECT_NAME: $TOTAL${NC}"
if [[ "$TOTAL" -eq 0 ]]; then
  echo "Нечего обрабатывать"; exit 0
fi

# 8. Прогон
PROCESSED=0; CHANGED=0; SKIPPED=0
while IFS= read -r file; do
  PROCESSED=$((PROCESSED+1))
  [[ $((PROCESSED % 50)) -eq 0 ]] && echo "  $PROCESSED/$TOTAL (изм $CHANGED, проп $SKIPPED)"

  rel_path="${file#$REPO_ROOT/}"
  output=$(dotnet "$DLL_PATH" -prj "$PRO_FILE" -fix "$file" -apply 2>&1) || true
  echo "=== $rel_path ===" >> "$LOG_FILE"
  echo "$output" >> "$LOG_FILE"; echo >> "$LOG_FILE"

  if echo "$output" | grep -q "ФАЙЛ ПРОПУЩЕН"; then
    reason=$(echo "$output" | grep -m1 'ПРОПУЩЕН\|препроцессор\|многострочный\|относительные\|разрешить' || echo "иная")
    printf '%s :: %s\n' "$rel_path" "$reason" >> "$SKIPPED_LIST"
    SKIPPED=$((SKIPPED+1))
  elif ! git -C "$REPO_ROOT" --no-pager diff --quiet -- "$rel_path" 2>/dev/null; then
    echo "$rel_path" >> "$CHANGED_LIST"
    CHANGED=$((CHANGED+1))
  fi
done < /tmp/project_files.txt

echo
echo "=== ОТЧЁТ ($SUBPROJECT_NAME) ==="
echo -e "Всего:    ${GREEN}$TOTAL${NC}"
echo -e "Изменено: ${GREEN}$CHANGED${NC}"
echo -e "Пропущено: ${YELLOW}$SKIPPED${NC}"
[[ -s "$CHANGED_LIST" ]] && { echo "Изменённые:"; head -20 "$CHANGED_LIST"; }
[[ -s "$SKIPPED_LIST" ]] && { echo "Пропущенные:"; cat "$SKIPPED_LIST"; }
echo -e "${GREEN}Полный лог: $LOG_FILE${NC}"
SH

bash /tmp/apply-include-rules.sh
```

## Лицензия

Внутренний инструмент проекта. Использование — на свой страх и риск; перед массовым
прогоном всегда коммить текущее состояние, чтобы иметь лёгкий откат.
