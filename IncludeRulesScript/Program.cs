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

/// <summary>Комментарии-разделители и порядок групп.</summary>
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

    public static IncludeGroup[] Order { get; } =
    {
        IncludeGroup.Own, IncludeGroup.Project, IncludeGroup.Common,
        IncludeGroup.ThirdParty, IncludeGroup.System, IncludeGroup.Generated,
    };
}

/// <summary>Распознанная строка #include.</summary>
internal sealed record ParsedInclude(int LineIndex, bool IsAngle, string RawPath, string TrailingComment);

/// <summary>Include после разрешения пути и классификации.</summary>
internal sealed record IncludeEntry(IncludeGroup Group, string Path, bool IsAngle, string TrailingComment);

/// <summary>Индекс заголовков репозитория: имя файла -> список относительных путей от корня.</summary>
internal sealed class HeaderIndex
{
    private static readonly string[] ScanRoots = { "Universe", "Common", "CommonGroup", "Libraries", "Base" };
    private static readonly string[] KnownRoots = { "Universe/", "Common/", "CommonGroup/", "Libraries/", "Base/" };
    private readonly Dictionary<string, List<string>> _byFileName = new(StringComparer.OrdinalIgnoreCase);

    public string RepoRoot { get; }
    public int Count => _byFileName.Values.Sum(v => v.Count);

    public HeaderIndex(string repoRoot)
    {
        RepoRoot = repoRoot;
        foreach (var root in ScanRoots)
        {
            var dir = Path.Combine(repoRoot, root);
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var ext = Path.GetExtension(file);
                if (ext is not (".h" or ".hpp" or ".hxx")) continue;
                var rel = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
                if (IsExcluded(rel)) continue;
                var name = Path.GetFileName(rel);
                if (!_byFileName.TryGetValue(name, out var list))
                    _byFileName[name] = list = new List<string>();
                list.Add(rel);
            }
        }
    }

    private static bool IsExcluded(string relPath)
    {
        var segments = relPath.Split('/');
        if (segments.Contains("build") || segments.Any(s => s.StartsWith("cmake-build"))) return true;
        var name = segments[^1];
        return name.StartsWith("moc_") || name.StartsWith("ui_") || name.StartsWith("qrc_");
    }

    /// <summary>Разрешает путь include в путь от корня репозитория. how — способ разрешения для предупреждений.</summary>
    public bool TryResolve(string rawPath, string includingFileAbs, out string repoRel, out string how)
    {
        repoRel = string.Empty;
        how = string.Empty;
        var raw = rawPath.Replace('\\', '/');

        // 1. Путь уже от корня репозитория.
        foreach (var root in KnownRoots)
        {
            if (!raw.StartsWith(root, StringComparison.Ordinal)) continue;
            repoRel = raw;
            how = File.Exists(Path.Combine(RepoRoot, raw)) ? "rooted" : "rooted-missing";
            return true;
        }

        // Каталог включающего файла и все его предки до корня (аналог INCLUDEPATH qmake).
        var dirs = new List<string>();
        for (var d = Path.GetDirectoryName(includingFileAbs); d is not null; d = Path.GetDirectoryName(d))
        {
            dirs.Add(d);
            if (Path.GetFullPath(d).Equals(Path.GetFullPath(RepoRoot), StringComparison.Ordinal)) break;
        }

        // 2. Относительный путь (../, ./) или путь от одного из каталогов-предков.
        foreach (var d in dirs)
        {
            var candidate = Path.GetFullPath(Path.Combine(d, raw));
            if (!File.Exists(candidate)) continue;
            repoRel = Path.GetRelativePath(RepoRoot, candidate).Replace('\\', '/');
            how = raw.Contains("../") ? "relative" : "includepath";
            return true;
        }

        // 3. Поиск по имени файла: точное совпадение суффикса пути.
        var name = Path.GetFileName(raw);
        if (_byFileName.TryGetValue(name, out var candidates))
        {
            var suffix = candidates
                .Where(c => c.Equals(raw, StringComparison.Ordinal) || c.EndsWith("/" + raw, StringComparison.Ordinal))
                .ToList();
            if (suffix.Count == 1) { repoRel = suffix[0]; how = "suffix"; return true; }
            if (suffix.Count > 1)
            {
                var inUniverse = suffix.Where(c => c.StartsWith("Universe/", StringComparison.Ordinal)).ToList();
                repoRel = inUniverse.Count == 1 ? inUniverse[0] : suffix[0];
                how = "suffix-ambiguous";
                return true;
            }
            if (!raw.Contains('/') && candidates.Count == 1) { repoRel = candidates[0]; how = "filename"; return true; }
            if (!raw.Contains('/') && candidates.Count > 1)
            {
                var inUniverse = candidates.Where(c => c.StartsWith("Universe/", StringComparison.Ordinal)).ToList();
                if (inUniverse.Count == 1) { repoRel = inUniverse[0]; how = "filename-ambiguous"; return true; }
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

/// <summary>Обработка одного файла: пересборка верхнего блока include.</summary>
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
        var text = (hasBom ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3) : Encoding.UTF8.GetString(bytes));
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n');

        // --- Сканируем верхний блок: пустые строки, комментарии, препроцессор; останавливаемся на первом коде.
        var collected = new List<ParsedInclude>();
        var inBlockComment = false;
        var stop = lines.Length;
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].Trim();
            if (inBlockComment) { if (t.Contains("*/")) inBlockComment = false; continue; }
            if (t.Length == 0) continue;
            if (t.StartsWith("/*")) { if (!t.Contains("*/")) inBlockComment = true; continue; }
            if (t.StartsWith("//")) continue;
            if (t.StartsWith("#"))
            {
                var m = IncludeRegex.Match(lines[i]);
                if (m.Success) collected.Add(Parse(m, i));
                continue; // прочий препроцессор (#pragma once, include guard)
            }
            stop = i;
            break;
        }

        if (collected.Count == 0)
        {
            report = sb.AppendLine("include-директивы в верхнем блоке не найдены — файл пропущен.").ToString();
            return false;
        }

        var first = collected[0].LineIndex;
        var last = collected[^1].LineIndex;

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

        foreach (var inc in collected)
        {
            if (inc.RawPath.EndsWith("\\"))
            {
                report = sb.AppendLine($"СТРОКА {inc.LineIndex + 1}: многострочный include — файл пропущен.").ToString();
                return false;
            }

            string path;
            bool keepRaw = false;
            if (inc.IsAngle)
            {
                path = inc.RawPath;
            }
            else if (_index.TryResolve(inc.RawPath, includingDir, out var repoRel, out var how))
            {
                path = repoRel;
                if (how is "rooted-missing") warnings.Add($"путь с префиксом, но файл не найден: {inc.RawPath}");
                if (how is "suffix-ambiguous" or "filename-ambiguous") warnings.Add($"неоднозначное имя '{inc.RawPath}' -> {repoRel} (проверьте вручную)");
                var group = Classifier.Classify(repoRel, false, targetBase, targetIsCpp);
                AddEntry(group, path, false);
                continue;
            }
            else
            {
                // Не разрешилось: сохраняем исходный путь, чтобы не сломать сборку.
                path = inc.RawPath;
                keepRaw = true;
                warnings.Add($"НЕ РАЗРЕШЁН путь '{inc.RawPath}' — оставлен как есть в группе проекта");
            }

            if (!keepRaw) continue;
            AddEntry(IncludeGroup.Project, path, false);
            continue;

            void AddEntry(IncludeGroup group, string p, bool isAngle)
            {
                var key = (isAngle ? "<" : "\"") + p;
                if (!seen.Add(key))
                {
                    warnings.Add($"дубликат include: {p} — второй удалён");
                    return;
                }
                entries.Add(new IncludeEntry(group, p, isAngle, inc.TrailingComment));
            }
        }

        // Системные (<...>) добавляем отдельным проходом, т.к. в цикле выше они не попадали в AddEntry.
        foreach (var inc in collected.Where(c => c.IsAngle))
        {
            var key = "<" + inc.RawPath;
            if (!seen.Add(key)) { warnings.Add($"дубликат include: <{inc.RawPath}> — второй удалён"); continue; }
            entries.Add(new IncludeEntry(IncludeGroup.System, inc.RawPath, true, inc.TrailingComment));
        }

        // --- Норма группы 6: generated только вместе с обёрткой ParsingTools.h.
        if (entries.Any(e => e.Group == IncludeGroup.Generated) &&
            !entries.Any(e => e.Path.EndsWith("ParsingTools/ParsingTools.h", StringComparison.Ordinal)))
        {
            warnings.Add("есть generated-заголовки, но нет #include \"Libraries/ThirdParty/ParsingTools/ParsingTools.h\" (норма группы 6)");
        }

        // --- Сборка нового блока: группы по порядку, внутри — сортировка по алфавиту, пустые группы пропускаются.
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
                var line = e.IsAngle ? $"#include <{e.Path}>" : $"#include \"{e.Path}\"";
                if (!string.IsNullOrEmpty(e.TrailingComment)) line += " " + e.TrailingComment;
                block.Add(line);
            }
        }

        // --- Замена блока [first..last] на новый.
        var result = new List<string>(lines.Length + block.Count + 2);
        for (var i = 0; i < first; i++) result.Add(lines[i]);
        if (first > 0 && !string.IsNullOrWhiteSpace(lines[first - 1])) result.Add("");
        result.AddRange(block);
        if (last + 1 < lines.Length && !string.IsNullOrWhiteSpace(lines[last + 1])) result.Add("");
        for (var i = last + 1; i < lines.Length; i++) result.Add(lines[i]);

        // --- Отчёт.
        sb.AppendLine($"Режим: {(apply ? "ПРИМЕНЕНИЕ" : "ПРОСМОТР (без записи, добавьте -apply)")}");
        foreach (var g in GroupInfo.Order)
        {
            var n = entries.Count(e => e.Group == g);
            if (n > 0) sb.AppendLine($"  {GroupInfo.Comment(g),-45} {n}");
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

    private static ParsedInclude Parse(Match m, int lineIndex)
    {
        var rest = m.Groups["rest"].Value.TrimEnd();
        var comment = rest.StartsWith("//") || rest.StartsWith("/*") ? rest.Trim() : string.Empty;
        return new ParsedInclude(lineIndex, m.Groups["open"].Value == "<", m.Groups["path"].Value, comment);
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

        var index = new HeaderIndex(repoRoot);
        Console.WriteLine($"Корень репозитория: {repoRoot}");
        Console.WriteLine($"Проиндексировано заголовков: {index.Count}");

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
            Console.WriteLine(fixer.Process(abs, apply, out var report) ? report : $"ОШИБКА: {report}");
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