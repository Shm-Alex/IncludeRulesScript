using System.Text;
using System.Text.RegularExpressions;

namespace IncludeRulesScript;

/// <summary>Группы include-директив согласно .clinerules/IncludeRules.md.</summary>
internal enum IncludeGroup
{
    Own = 1,
    Project = 2,
    Common = 3,
    ThirdParty = 4,
    System = 5,
    Generated = 6,
}

/// <summary>Комментарии-разделители, порядок групп и поиск уже существующих разделителей.</summary>
internal static class GroupInfo
{
    public static string Comment(IncludeGroup g) => g switch
    {
        IncludeGroup.Own => "/**Свой header**/",
        IncludeGroup.Project => "/**Headers проекта**/",
        IncludeGroup.Common => "/**Общие модули**/",
        IncludeGroup.ThirdParty => "/**Vendored third-party**/",
        IncludeGroup.System => "/**Системные и установленные библиотеки**/",
        IncludeGroup.Generated => "/**Generated Headers**/",
        _ => throw new ArgumentOutOfRangeException(nameof(g)),
    };

    // Системные — ПОСЛЕДНИМИ: это превращает компиляцию в естественный тест
    // самодостаточности проектных заголовков. Generated — перед системными,
    // сразу после ParsingTools.h (группа 4), который служит мостом системных
    // зависимостей для ANTLR-заголовков.
    public static IncludeGroup[] Order { get; } =
    {
        IncludeGroup.Own,
        IncludeGroup.Project,
        IncludeGroup.Common,
        IncludeGroup.ThirdParty,
        IncludeGroup.Generated,
        IncludeGroup.System,
    };

    /// <summary>
    /// Ищет уже существующие комментарии-разделители (оставленные прошлым прогоном или руками),
    /// чтобы удалить их и не дублировать при повторной фиксации.
    /// </summary>
    public static Regex ExistingCommentRegex { get; } = new(
        @"^/\*\*\s*(Свой header|Headers проекта|Общие модули|Vendored third-party|Системные и установленные библиотеки|Generated Headers)\s*\*\*/$",
        RegexOptions.Compiled);
}

/// <summary>Распознанная строка #include вместе с прикреплёнными комментариями.</summary>
internal sealed record ParsedInclude(
    int LineIndex,
    bool IsAngle,
    string RawPath,
    string TrailingComment,
    IReadOnlyList<string> LeadingComments,
    IReadOnlyList<string> AfterComments);

/// <summary>Include после разрешения пути и классификации.</summary>
internal sealed record IncludeEntry(
    IncludeGroup Group,
    string Path,
    bool IsAngle,
    string TrailingComment,
    IReadOnlyList<string> LeadingComments,
    IReadOnlyList<string> AfterComments);

/// <summary>
/// Минимальный парсер qmake .pro/.pri: извлекает INCLUDEPATH, HEADERS, SOURCES.
/// Понимает: рекурсию include(...), $$PWD, переносы строк "\", комментарии (#).
/// Игнорирует: скоупы (unix {}), функции ($$files()), условия — они не влияют на списки файлов.
/// </summary>
internal sealed class ProFileParser
{
    private static readonly Regex IncludeRe = new(@"^include\(\s*(?<p>[^)]+?)\s*\)", RegexOptions.Compiled);
    private static readonly Regex AssignRe = new(@"^(?<var>HEADERS|SOURCES|INCLUDEPATH)\s*\+=?\s*(?<rest>.*)$", RegexOptions.Compiled);

    private readonly string _repoRoot;
    private readonly HashSet<string> _visited = new(StringComparer.Ordinal);

    /// <summary>Каталоги INCLUDEPATH относительно корня репозитория, в порядке qmake.</summary>
    public List<string> IncludePaths { get; } = new();

    /// <summary>Файлы проекта (HEADERS + SOURCES) относительно корня репозитория.</summary>
    public List<string> Files { get; } = new();

    public ProFileParser(string repoRoot) => _repoRoot = Path.GetFullPath(repoRoot);

    public void Parse(string proOrPriAbsPath)
    {
        var full = Path.GetFullPath(proOrPriAbsPath);
        if (!File.Exists(full) || !_visited.Add(full)) return;
        var dir = Path.GetDirectoryName(full)!;

        string? currentVar = null;
        foreach (var rawLine in File.ReadLines(full))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;

            var inc = IncludeRe.Match(line);
            if (inc.Success)
            {
                var p = Expand(inc.Groups["p"].Value.Trim().Trim('"'), dir);
                if (p is not null) Parse(p);
                continue;
            }

            string var;
            string rest;
            var assign = AssignRe.Match(line);
            if (assign.Success)
            {
                var = assign.Groups["var"].Value;
                rest = assign.Groups["rest"].Value;
            }
            else if (currentVar is not null && line.IndexOf('=') < 0)
            {
                var = currentVar;   // строка-продолжение блока HEADERS/SOURCES/INCLUDEPATH
                rest = line;
            }
            else
            {
                currentVar = null;  // посторонняя строка (скоуп, флаг) — блок завершён
                continue;
            }

            var continues = rest.EndsWith('\\');
            if (continues) rest = rest[..^1];
            AddTokens(var, rest, dir);
            currentVar = continues ? var : null;
        }
    }

    private void AddTokens(string var, string chunk, string baseDir)
    {
        foreach (var token in chunk.Split(' ', '\t'))
        {
            var t = token.Trim().Trim('"');
            if (t.Length == 0) continue;
            var expanded = Expand(t, baseDir);
            var rel = expanded is null ? null : ToRepoRel(expanded);
            if (rel is null) continue;
            // Защита от мусора: файл/каталог должен реально существовать.
            var abs = Path.Combine(_repoRoot, rel);
            if (var == "INCLUDEPATH" ? !Directory.Exists(abs) : !File.Exists(abs)) continue;
            if (var == "INCLUDEPATH") IncludePaths.Add(rel);
            else Files.Add(rel);
        }
    }

    /// <summary>Раскрывает $$PWD и превращает токен в абсолютный нормализованный путь.</summary>
    private static string? Expand(string token, string baseDir)
    {
        if (token.Contains("$$PWD"))
            token = token.Replace("$$PWD", baseDir);
        else if (token.Contains("$$"))
            return null;    // неизвестная qmake-переменная — пропускаем
        return Path.GetFullPath(Path.Combine(baseDir, token));
    }

    private string? ToRepoRel(string abs)
    {
        if (!abs.StartsWith(_repoRoot, StringComparison.Ordinal)) return null;   // /usr/local и т.п.
        var rel = Path.GetRelativePath(_repoRoot, abs).Replace('\\', '/');
        return rel == "." ? null : rel;
    }
}

/// <summary>Индекс заголовков репозитория: словари имён + INCLUDEPATH из .pro для разрешения include'ов.</summary>
internal sealed class HeaderIndex
{
    private static readonly string[] ScanRoots = { "Common", "CommonGroup", "Libraries", "Base", "Universe" };
    private static readonly string[] KnownRoots = { "Universe/", "Common/", "CommonGroup/", "Libraries/", "Base/" };

    private readonly Dictionary<string, List<string>> _byFileName = new(StringComparer.OrdinalIgnoreCase);

    public string RepoRoot { get; }
    public IReadOnlyList<string> IncludePaths { get; }
    public int Count => _byFileName.Values.Sum(v => v.Count);

    public HeaderIndex(string repoRoot, string? proPath)
    {
        RepoRoot = Path.GetFullPath(repoRoot);

        // 1. Авторитетный источник: .pro (порядок INCLUDEPATH + HEADERS/SOURCES, включая generated и tests.pri)
        var parser = new ProFileParser(RepoRoot);
        if (proPath is not null) parser.Parse(proPath);
        parser.Parse(Path.Combine(RepoRoot, "Universe", "Universe.pro")); // дедупликация через _visited

        foreach (var f in parser.Files) Add(f);

        // 2. Страховка и покрытие Common/CommonGroup/Libraries/Base: обход файловой системы
        foreach (var root in ScanRoots)
        {
            var dir = Path.Combine(RepoRoot, root);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var ext = Path.GetExtension(file);
                if (ext is not (".h" or ".hpp" or ".hxx")) continue;
                var rel = Path.GetRelativePath(RepoRoot, file).Replace('\\', '/');
                if (IsExcluded(rel)) continue;
                Add(rel);
            }
        }

        IncludePaths = parser.IncludePaths.Distinct(StringComparer.Ordinal).ToList();
    }

    private void Add(string repoRel)
    {
        var name = Path.GetFileName(repoRel);
        if (!_byFileName.TryGetValue(name, out var list))
            _byFileName[name] = list = new List<string>();
        if (!list.Contains(repoRel)) list.Add(repoRel);
    }

    private static bool IsExcluded(string relPath)
    {
        var segments = relPath.Split('/');
        if (segments.Contains("build") || segments.Any(s => s.StartsWith("cmake-build"))) return true;
        var name = segments[^1];
        return name.StartsWith("moc_") || name.StartsWith("ui_") || name.StartsWith("qrc_");
    }

    /// <summary>
    /// Разрешает путь include в путь от корня репозитория, повторяя логику компилятора:
    /// 1) путь уже от корня; 2) каталог включающего файла (так живут "../" и однопапочные);
    /// 3) INCLUDEPATH из .pro в порядке qmake; 4) словарь имён с суффикс-матчингом хвоста.
    /// </summary>
    public bool TryResolve(string rawPath, string includingDirAbs, out string repoRel, out string how)
    {
        repoRel = string.Empty;
        how = string.Empty;
        var raw = rawPath.Replace('\\', '/');

        // 1. Путь уже от корня репозитория
        foreach (var root in KnownRoots)
        {
            if (!raw.StartsWith(root, StringComparison.Ordinal)) continue;
            repoRel = raw;
            how = File.Exists(Path.Combine(RepoRoot, raw)) ? "rooted" : "rooted-missing";
            return true;
        }

        // 2. Кавычковый include: сначала каталог самого включающего файла (сюда попадают все "../")
        var local = Path.GetFullPath(Path.Combine(includingDirAbs, raw));
        if (File.Exists(local) && local.StartsWith(RepoRoot, StringComparison.Ordinal))
        {
            repoRel = Path.GetRelativePath(RepoRoot, local).Replace('\\', '/');
            how = "local";
            return true;
        }

        // 3. INCLUDEPATH из .pro в порядке qmake — ровно как ищет компилятор
        foreach (var p in IncludePaths)
        {
            var candidate = Path.GetFullPath(Path.Combine(RepoRoot, p, raw));
            if (!File.Exists(candidate)) continue;
            repoRel = Path.GetRelativePath(RepoRoot, candidate).Replace('\\', '/');
            how = "includepath";
            return true;
        }

        // 4. Фолбэк: имя файла + суффикс "хвоста" пути (после отброшенных ../ и ./)
        var tail = raw;
        while (tail.StartsWith("../")) tail = tail[3..];
        while (tail.StartsWith("./")) tail = tail[2..];
        var name = Path.GetFileName(tail);
        if (_byFileName.TryGetValue(name, out var candidates))
        {
            var suffix = candidates
                .Where(c => c.Equals(tail, StringComparison.Ordinal) || c.EndsWith("/" + tail, StringComparison.Ordinal))
                .ToList();
            if (suffix.Count == 1)
            {
                repoRel = suffix[0];
                how = "suffix";
                return true;
            }
            if (suffix.Count > 1)
            {
                var inUniverse = suffix.Where(c => c.StartsWith("Universe/", StringComparison.Ordinal)).ToList();
                repoRel = inUniverse.Count == 1 ? inUniverse[0] : suffix[0];
                how = "suffix-ambiguous";
                return true;
            }
        }

        return false;
    }
}

/// <summary>Классификация разрешённого пути по группам.</summary>
internal static class Classifier
{
    public static IncludeGroup Classify(string repoRel, bool isAngle, string targetBaseName, bool targetIsCpp)
    {
        if (isAngle) return IncludeGroup.System;
        if (repoRel.Contains("/generated/")) return IncludeGroup.Generated;
        if (targetIsCpp)
        {
            var fn = Path.GetFileName(repoRel);
            if (fn == targetBaseName + ".h" || fn == targetBaseName + ".hpp") return IncludeGroup.Own;
        }
        if (repoRel.StartsWith("Universe/", StringComparison.Ordinal)) return IncludeGroup.Project;
        if (repoRel.StartsWith("Common/", StringComparison.Ordinal) ||
            repoRel.StartsWith("CommonGroup/", StringComparison.Ordinal) ||
            repoRel.StartsWith("Base/", StringComparison.Ordinal)) return IncludeGroup.Common;
        if (repoRel.StartsWith("Libraries/", StringComparison.Ordinal)) return IncludeGroup.ThirdParty;
        return IncludeGroup.Project;
    }
}

/// <summary>Обработка одного файла: пересборка верхнего блока include без дублирования разделителей.</summary>
internal sealed class FileFixer
{
    private static readonly Regex IncludeRegex = new(
        @"^[ \t]*#[ \t]*include[ \t]*(?<open>[<""])(?<path>[^>""]+)(?<close>[>""])(?<rest>.*)$",
        RegexOptions.Compiled);

    private readonly HeaderIndex _index;

    public FileFixer(HeaderIndex index) => _index = index;

    public bool Process(string absPath, bool apply, out string report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"=== {Path.GetRelativePath(_index.RepoRoot, absPath)} ===");

        var bytes = File.ReadAllBytes(absPath);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = hasBom ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : Encoding.UTF8.GetString(bytes);
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n');

        // --- Сканируем верхний блок: пустые строки, комментарии, препроцессор; останавливаемся на первом коде.
        // Попутно запоминаем СТАРЫЕ комментарии-разделители групп, чтобы удалить их и не дублировать.
        var collected = new List<ParsedInclude>();
        var oldGroupComments = new List<int>();
        var commentLines = new List<int>();      // индексы сохраняемых комментариев — для диапазона замены
        var pending = new List<string>();
        var inBlockComment = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].Trim();
            if (inBlockComment)
            {
                pending.Add(lines[i]); commentLines.Add(i);
                if (t.Contains("*/")) inBlockComment = false;
                continue;
            }
            if (t.Length == 0) continue;
            if (t.StartsWith("/*"))
            {
                if (GroupInfo.ExistingCommentRegex.IsMatch(t)) oldGroupComments.Add(i);   // разделитель — регенерируется
                else { pending.Add(lines[i]); commentLines.Add(i); }
                if (!t.Contains("*/")) inBlockComment = true;
                continue;
            }
            if (t.StartsWith("//"))
            {
                pending.Add(lines[i]); commentLines.Add(i);
                continue;
            }
            if (t.StartsWith("#"))
            {
                var m = IncludeRegex.Match(lines[i]);
                if (m.Success)
                {
                    var inc = ParseInclude(m, i);
                    if (collected.Count == 0)
                    {
                        // Комментарии до первого include — Leading первого include
                        inc = inc with { LeadingComments = pending.ToList() };
                    }
                    else
                    {
                        // Комментарии между предыдущим и этим include — After предыдущего
                        var prev = collected[collected.Count - 1];
                        collected[collected.Count - 1] = prev with
                        {
                            AfterComments = prev.AfterComments.Concat(pending).ToList()
                        };
                    }
                    pending.Clear();
                    collected.Add(inc);
                }
                continue;   // прочий препроцессор (#pragma once, include guard)
            }
            break;          // первая строка кода — конец блока include
        }
        // Хвостовые комментарии после последнего include — к нему же
        if (pending.Count > 0 && collected.Count > 0)
        {
            var tailIdx = collected.Count - 1;
            var tailInc = collected[tailIdx];
            collected[tailIdx] = tailInc with
            {
                AfterComments = tailInc.AfterComments.Concat(pending).ToList()
            };
            pending.Clear();
        }

        if (collected.Count == 0)
        {
            report = sb.AppendLine("include-директивы в верхнем блоке не найдены — файл пропущен.").ToString();
            return false;
        }

        // --- Диапазон замены: include'ы + старые комментарии-разделители + сохраняемые комментарии
        var blockIndices = collected.Select(c => c.LineIndex)
            .Concat(oldGroupComments)
            .Concat(commentLines)
            .ToList();
        var first = blockIndices.Min();
        var last = blockIndices.Max();

        // --- Защита: внутри заменяемого блока не должно быть препроцессора кроме include (#ifdef и т.п.).
        for (var i = first; i <= last; i++)
        {
            var t = lines[i].Trim();
            if (t.StartsWith("#") && !IncludeRegex.IsMatch(lines[i]))
            {
                report = sb.AppendLine($"СТРОКА {i + 1}: препроцессор внутри блока include ({t}) — файл пропущен, правьте руками.").ToString();
                return false;
            }
        }

        // --- Разрешение путей и классификация.
        var targetBase = Path.GetFileNameWithoutExtension(absPath);
        var targetIsCpp = Path.GetExtension(absPath) is ".cpp" or ".cxx" or ".cc";
        var includingDir = Path.GetDirectoryName(absPath)!;
        var entries = new List<IncludeEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var unresolved = new List<string>();

        foreach (var inc in collected)
        {
            if (inc.RawPath.EndsWith("\\"))
            {
                report = sb.AppendLine($"СТРОКА {inc.LineIndex + 1}: многострочный include — файл пропущен.").ToString();
                return false;
            }

            if (inc.IsAngle)
            {
                AddEntry(IncludeGroup.System, inc.RawPath, true, inc);
                continue;
            }

            if (_index.TryResolve(inc.RawPath, includingDir, out var repoRel, out var how))
            {
                if (how == "rooted-missing") warnings.Add($"путь с префиксом, но файл не найден: {inc.RawPath}");
                if (how is "suffix-ambiguous" or "filename-ambiguous")
                    warnings.Add($"неоднозначное имя '{inc.RawPath}' -> {repoRel} (проверьте вручную)");
                AddEntry(Classifier.Classify(repoRel, false, targetBase, targetIsCpp), repoRel, false, inc);
            }
            else
            {
                unresolved.Add(inc.RawPath);
            }
        }

        void AddEntry(IncludeGroup group, string path, bool isAngle, ParsedInclude inc)
        {
            var key = (isAngle ? "<" : "\"") + path;
            if (!seen.Add(key))
            {
                warnings.Add($"дубликат include: {path} — второй удалён вместе с его комментариями");
                return;
            }
            entries.Add(new IncludeEntry(group, path, isAngle, inc.TrailingComment,
                inc.LeadingComments, inc.AfterComments));
        }

        // --- Предохранитель: неразрешённый include = файл не трогаем вообще.
        if (unresolved.Count > 0)
        {
            report = sb.AppendLine($"ФАЙЛ ПРОПУЩЕН: не удалось разрешить пути: {string.Join(", ", unresolved)}").ToString();
            return false;
        }

        // --- Норма группы 5 (Generated): generated только вместе с обёрткой ParsingTools.h в группе 4.
        if (entries.Any(e => e.Group == IncludeGroup.Generated) &&
            !entries.Any(e => e.Path.EndsWith("ParsingTools/ParsingTools.h", StringComparison.Ordinal)))
        {
            warnings.Add("есть generated-заголовки, но нет #include \"Libraries/ThirdParty/ParsingTools/ParsingTools.h\" (норма моста ParsingTools → generated)");
        }

        // --- Сборка нового блока: группы по порядку, внутри — сортировка по алфавиту, пустые группы пропускаются.
        // Комментарии едут вместе со своим include.
        var block = new List<string>();
        foreach (var g in GroupInfo.Order)
        {
            var list = entries.Where(e => e.Group == g)
                              .OrderBy(e => e.Path, StringComparer.Ordinal)
                              .ToList();
            if (list.Count == 0) continue;
            if (block.Count > 0) block.Add("");
            block.Add(GroupInfo.Comment(g));
            foreach (var e in list)
            {
                foreach (var c in e.LeadingComments) block.Add(c);
                var line = e.IsAngle ? $"#include <{e.Path}>" : $"#include \"{e.Path}\"";
                if (!string.IsNullOrEmpty(e.TrailingComment)) line += " " + e.TrailingComment;
                block.Add(line);
                foreach (var c in e.AfterComments) block.Add(c);
            }
        }

        // --- Двойная страховка: в новом блоке не должно остаться относительных путей.
        if (block.Any(l => l.StartsWith("#include") && Regex.IsMatch(l, "\"\\.{1,2}/")))
        {
            report = sb.AppendLine("ФАЙЛ ПРОПУЩЕН: в новом блоке остались относительные пути.").ToString();
            return false;
        }

        // --- Замена диапазона [first..last] на новый блок.
        var result = new List<string>(lines.Length + block.Count + 2);
        for (var i = 0; i < first; i++) result.Add(lines[i]);
        if (first > 0 && !string.IsNullOrWhiteSpace(lines[first - 1])) result.Add("");
        result.AddRange(block);
        if (last + 1 < lines.Length && !string.IsNullOrWhiteSpace(lines[last + 1])) result.Add("");
        for (var i = last + 1; i < lines.Length; i++) result.Add(lines[i]);

        // --- Отчёт.
        sb.AppendLine($"Режим: {(apply ? "ПРИМЕНЕНИЕ" : "ПРОСМОТР (без записи, добавьте -apply)")}");
        if (oldGroupComments.Count > 0)
            sb.AppendLine($"Удалено старых комментариев-разделителей: {oldGroupComments.Count}");
        foreach (var g in GroupInfo.Order)
        {
            var n = entries.Count(e => e.Group == g);
            if (n > 0) sb.AppendLine($"  {GroupInfo.Comment(g),-48} {n}");
        }
        foreach (var w in warnings) sb.AppendLine($"  ВНИМАНИЕ: {w}");
        sb.AppendLine("--- новый блок ---");
        foreach (var l in block) sb.AppendLine("  " + l);
        sb.AppendLine("-----------------");

        if (apply)
        {
            File.WriteAllBytes(absPath, new UTF8Encoding(hasBom).GetBytes(string.Join(newline, result)));
            sb.AppendLine("ФАЙЛ ЗАПИСАН.");
        }

        report = sb.ToString();
        return true;
    }

    private static ParsedInclude ParseInclude(Match m, int lineIndex)
    {
        // Trim(), а не TrimEnd(): trailing-комментарий начинается с пробела (" //std::set"),
        // и без Trim() StartsWith("//") не срабатывал — комментарий терялся.
        var rest = m.Groups["rest"].Value.Trim();
        var comment = rest.StartsWith("//") || rest.StartsWith("/*") ? rest : string.Empty;
        return new ParsedInclude(lineIndex, m.Groups["open"].Value == "<", m.Groups["path"].Value,
            comment, Array.Empty<string>(), Array.Empty<string>());
    }
}

internal static class Program
{
    public static int Main(string[] args)
    {
        string? prj = null;
        var fixes = new List<string>();
        var apply = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-prj" or "--project":
                    prj = args[++i];
                    break;
                case "-fix" or "--fix":
                    while (i + 1 < args.Length && !args[i + 1].StartsWith('-')) fixes.Add(args[++i]);
                    break;
                case "-apply" or "--apply":
                    apply = true;
                    break;
                default:
                    Console.Error.WriteLine($"Неизвестный аргумент: {args[i]}");
                    return 2;
            }
        }

        if (prj is null || fixes.Count == 0)
        {
            Console.Error.WriteLine(
                "Использование: IncludeRulesScript -prj <путь к .pro или каталогу> -fix <файл> [файл2 ...] [-apply]\n" +
                "Без -apply показывает, что изменится, не записывая файл.");
            return 2;
        }

        var repoRoot = DetectRepoRoot(Path.GetFullPath(prj));
        if (repoRoot is null)
        {
            Console.Error.WriteLine("Не удалось найти корень репозитория (каталог с Universe/ и Libraries/).");
            return 2;
        }

        var proAbs = Path.GetFullPath(prj);
        if (!proAbs.EndsWith(".pro", StringComparison.OrdinalIgnoreCase))
        {
            var universePro = Path.Combine(repoRoot, "Universe", "Universe.pro");
            if (File.Exists(universePro)) proAbs = universePro;
        }

        var index = new HeaderIndex(repoRoot, proAbs);
        Console.WriteLine($"Корень репозитория: {repoRoot}");
        Console.WriteLine($"INCLUDEPATH из .pro: {index.IncludePaths.Count} каталогов; файлов в словаре: {index.Count}");

        var fixer = new FileFixer(index);
        var failed = 0;
        foreach (var f in fixes)
        {
            var abs = Path.GetFullPath(f);
            if (!File.Exists(abs))
            {
                Console.Error.WriteLine($"Файл не найден: {f}");
                failed++;
                continue;
            }
            if (fixer.Process(abs, apply, out var report))
                Console.WriteLine(report);
            else
            {
                Console.Error.WriteLine(report);
                failed++;
            }
        }

        return failed == 0 ? 0 : 1;
    }

    /// <summary>Ищет корень репозитория: ближайший каталог-предок, содержащий Universe/ и Libraries/.</summary>
    private static string? DetectRepoRoot(string startPath)
    {
        var dir = File.Exists(startPath) ? Path.GetDirectoryName(startPath)! : startPath;
        for (var d = Path.GetFullPath(dir); d is not null; d = Path.GetDirectoryName(d))
        {
            if (Directory.Exists(Path.Combine(d, "Universe")) && Directory.Exists(Path.Combine(d, "Libraries")))
                return d;
        }
        return null;
    }
}