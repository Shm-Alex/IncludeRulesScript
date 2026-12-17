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

RED='\033[0;31m'
GREEN='\033[0;32m'
YELLOW='\033[1;33m'
NC='\033[0m'

SCRIPT_DIR="/tmp/IncludeRulesScript"
REPO_URL="https://github.com/Shm-Alex/IncludeRulesScript.git"

CHANGED_LIST="/tmp/include_changed.txt"
SKIPPED_LIST="/tmp/include_skipped.txt"
LOG_FILE="/tmp/include_apply.log"

> "$CHANGED_LIST"
> "$SKIPPED_LIST"
> "$LOG_FILE"

echo "=== Автоматический рефакторинг include-директив ==="
echo ""

# Поиск корня проекта (первый .pro файл в подпапке)
find_project_root() {
    local dir="$1"
    while [[ "$dir" != "/" ]]; do
        local pro_file=$(find "$dir" -maxdepth 2 -name "*.pro" -type f 2>/dev/null | head -1)
        if [[ -n "$pro_file" ]]; then
            echo "$dir"
            return 0
        fi
        dir="$(dirname "$dir")"
    done
    return 1
}

CURRENT_DIR="$(pwd)"
PROJECT_ROOT=$(find_project_root "$CURRENT_DIR")

if [[ -z "$PROJECT_ROOT" ]]; then
    echo -e "${RED}ОШИБКА: Не найден .pro в текущей директории или выше${NC}"
    echo "Запустите скрипт из папки проекта"
    exit 1
fi

echo -e "${GREEN}Корень проекта: $PROJECT_ROOT${NC}"
cd "$PROJECT_ROOT"

# Проверка чистоты git
echo ""
echo "Проверка чистоты git..."
if [[ -n "$(git status --porcelain)" ]]; then
    echo -e "${RED}ОШИБКА: Рабочее дерево не чистое${NC}"
    git status --short | head -10
    exit 1
fi
echo -e "${GREEN}Рабочее дерево чистое${NC}"

# Клонирование/обновление IncludeRulesScript
echo ""
echo "Подготовка IncludeRulesScript..."
if [[ ! -d "$SCRIPT_DIR" ]]; then
    echo "Клонирование $REPO_URL..."
    git clone "$REPO_URL" "$SCRIPT_DIR"
else
    echo "Обновление $SCRIPT_DIR..."
    cd "$SCRIPT_DIR"
    git pull origin "$(git rev-parse --abbrev-ref HEAD)"
    cd "$PROJECT_ROOT"
fi

# Проверка .NET SDK 8
echo ""
echo "Проверка .NET SDK..."

check_dotnet() {
    if ! command -v dotnet &> /dev/null; then
        return 1
    fi
    local version=$(dotnet --list-sdks | grep -oE '^8\.[0-9]+' | head -1)
    if [[ -z "$version" ]]; then
        return 1
    fi
    echo -e "${GREEN}Найден .NET SDK $version${NC}"
    return 0
}

if ! check_dotnet; then
    echo -e "${YELLOW}.NET SDK 8 не найден, устанавливаю...${NC}"
    
    if [[ -f /etc/os-release ]]; then
        . /etc/os-release
        if [[ "$ID" == "ubuntu" ]] || [[ "$ID" == "debian" ]]; then
            echo "Установка через пакетный менеджер..."
            wget https://packages.microsoft.com/config/ubuntu/$(lsb_release -rs)/packages-microsoft-prod.deb -O /tmp/packages-microsoft-prod.deb
            sudo dpkg -i /tmp/packages-microsoft-prod.deb
            sudo apt-get update
            sudo apt-get install -y dotnet-sdk-8.0
        else
            echo "Установка через скрипт Microsoft..."
            curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0
        fi
    else
        curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0
    fi
    
    export PATH="$HOME/.dotnet:$PATH"
    
    if ! check_dotnet; then
        echo -e "${RED}ОШИБКА: Не удалось установить .NET SDK 8${NC}"
        exit 1
    fi
fi

export PATH="$HOME/.dotnet:$PATH"

# Сборка IncludeRulesScript
echo ""
echo "Сборка IncludeRulesScript..."
cd "$SCRIPT_DIR"
dotnet build -c Release IncludeRulesScript/IncludeRulesScript.csproj
echo -e "${GREEN}Сборка успешна${NC}"
cd "$PROJECT_ROOT"

# Поиск файлов проекта
echo ""
echo "Поиск файлов проекта..."
find "$PROJECT_ROOT/Universe" -type f \( \
    -name '*.h' -o -name '*.hpp' -o -name '*.hxx' \
    -o -name '*.cpp' -o -name '*.cxx' -o -name '*.cc' \
    \) \
    ! -path '*/generated/*' \
    ! -path '*/build/*' \
    ! -path '*/cmake-build*' \
    ! -name 'moc_*' \
    ! -name 'ui_*' \
    ! -name 'qrc_*' \
    | sort > /tmp/project_files.txt

TOTAL_FILES=$(wc -l < /tmp/project_files.txt)
echo -e "${GREEN}Найдено файлов: $TOTAL_FILES${NC}"

# Применение IncludeRulesScript
echo ""
echo "Применение рефакторинга..."

PROCESSED=0
CHANGED=0
SKIPPED=0

DLL_PATH="$SCRIPT_DIR/IncludeRulesScript/bin/Release/net8.0/IncludeRulesScript.dll"
PRO_FILE=$(find "$PROJECT_ROOT" -maxdepth 2 -name "*.pro" -type f | head -1)

while IFS= read -r file; do
    PROCESSED=$((PROCESSED + 1))
    
    if [[ $((PROCESSED % 50)) -eq 0 ]]; then
        echo "Обработано: $PROCESSED / $TOTAL_FILES (изменено: $CHANGED, пропущено: $SKIPPED)"
    fi
    
    rel_path="${file#$PROJECT_ROOT/}"
    
    output=$(dotnet "$DLL_PATH" -prj "$PRO_FILE" -fix "$file" -apply 2>&1) || true
    exit_code=$?
    
    echo "=== $rel_path ===" >> "$LOG_FILE"
    echo "$output" >> "$LOG_FILE"
    echo "" >> "$LOG_FILE"
    
    if [[ $exit_code -ne 0 ]]; then
        reason="неизвестная ошибка"
        if echo "$output" | grep -q "ФАЙЛ ПРОПУЩЕН: не удалось разрешить пути"; then
            reason="неразрешённые пути"
        elif echo "$output" | grep -q "препроцессор внутри блока include"; then
            reason="препроцессор внутри блока include"
        elif echo "$output" | grep -q "многострочный include"; then
            reason="многострочный include"
        fi
        echo "$rel_path :: $reason" >> "$SKIPPED_LIST"
        SKIPPED=$((SKIPPED + 1))
    else
        if ! git diff --quiet -- "$file" 2>/dev/null; then
            echo "$rel_path" >> "$CHANGED_LIST"
            CHANGED=$((CHANGED + 1))
        fi
    fi
done < /tmp/project_files.txt

echo ""
echo "Обработка завершена"
echo ""
echo "=== ОТЧЁТ ==="
echo ""
echo -e "Всего обработано: ${GREEN}$TOTAL_FILES${NC}"
echo -e "Изменено: ${GREEN}$CHANGED${NC}"
echo -e "Пропущено: ${YELLOW}$SKIPPED${NC}"
echo ""

if [[ -s "$CHANGED_LIST" ]]; then
    echo -e "${GREEN}Изменённые файлы ($CHANGED):${NC}"
    echo "Список: $CHANGED_LIST"
    head -20 "$CHANGED_LIST"
    [[ $CHANGED -gt 20 ]] && echo "... и ещё $((CHANGED - 20)) файлов"
fi

if [[ -s "$SKIPPED_LIST" ]]; then
    echo -e "${YELLOW}Пропущенные файлы ($SKIPPED):${NC}"
    echo "Список: $SKIPPED_LIST"
    cat "$SKIPPED_LIST"
fi

echo ""
echo -e "${GREEN}Полный лог: $LOG_FILE${NC}"
echo ""
echo "Следующие шаги:"
echo "1. git diff"
echo "2. git add -A && git commit -m 'refactor(Universe): нормализация include-директив'"
SH

bash /tmp/apply-include-rules.sh
```

## Лицензия

Внутренний инструмент проекта. Использование — на свой страх и риск; перед массовым
прогоном всегда коммить текущее состояние, чтобы иметь лёгкий откат.
