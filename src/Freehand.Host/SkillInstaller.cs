using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Freehand.Agents.Host;

/// <summary>Целевая папка установки скиллов.</summary>
public enum SkillInstallTarget
{
    /// <summary>Системная рабочая папка Freehand (<c>~/.freehand/skills</c>).</summary>
    System,

    /// <summary>Папка текущего проекта (<c>&lt;workdir&gt;/.freehand/skills</c>).</summary>
    Project,
}

/// <summary>Разобранная ссылка на GitHub-репозиторий (с опциональной веткой и подпапкой).</summary>
public sealed record GitHubSourceSpec(string Owner, string Repo, string? Branch = null, string? SubPath = null);

/// <summary>Найденный кандидат скилла, готовый к установке.</summary>
public sealed record DiscoveredSkillCandidate(
    string Name,
    string Slug,
    string Description,
    string? Category,
    IReadOnlyList<string> Tags,
    string SourceDirectory,
    string SourceSkillFile,
    string RelativePath,
    bool IsSingleFile,
    bool AlreadyInstalled);

/// <summary>Результат сканирования локальной папки или GitHub-репозитория на наличие скиллов.</summary>
public sealed class SkillDiscoveryResult : IDisposable
{
    private readonly string? tempDirectoryToCleanup;

    /// <summary>Создаёт результат поиска скиллов.</summary>
    public SkillDiscoveryResult(
        string sourceInput,
        string sourceLabel,
        string resolvedRootPath,
        IReadOnlyList<DiscoveredSkillCandidate> candidates,
        string? tempDirectoryToCleanup = null)
    {
        this.SourceInput = sourceInput;
        this.SourceLabel = sourceLabel;
        this.ResolvedRootPath = resolvedRootPath;
        this.Candidates = candidates;
        this.tempDirectoryToCleanup = tempDirectoryToCleanup;
    }

    /// <summary>Исходная строка источника, введённая пользователем.</summary>
    public string SourceInput { get; }

    /// <summary>Человекочитаемое описание источника (например, GitHub-репозиторий или локальный путь).</summary>
    public string SourceLabel { get; }

    /// <summary>Фактический каталог на диске, в котором производился поиск.</summary>
    public string ResolvedRootPath { get; }

    /// <summary>Найденные скиллы.</summary>
    public IReadOnlyList<DiscoveredSkillCandidate> Candidates { get; }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (string.IsNullOrWhiteSpace(this.tempDirectoryToCleanup))
        {
            return;
        }

        try
        {
            if (Directory.Exists(this.tempDirectoryToCleanup))
            {
                Directory.Delete(this.tempDirectoryToCleanup, recursive: true);
            }
        }
        catch
        {
            // Временная папка может быть занята антивирусом на Windows — игнорируем при очистке.
        }
    }
}

/// <summary>Итог установки выбранных скиллов.</summary>
public sealed record SkillInstallResult(
    IReadOnlyList<string> InstalledNames,
    IReadOnlyList<string> UpdatedNames,
    IReadOnlyList<string> SkippedNames,
    string TargetDirectory)
{
    /// <summary>Общее количество установленных и обновлённых скиллов.</summary>
    public int AppliedCount => this.InstalledNames.Count + this.UpdatedNames.Count;
}

/// <summary>
/// Установщик скиллов (формат <c>SKILL.md</c>) из локальных папок и GitHub-репозиториев
/// в системную папку Freehand (<c>~/.freehand/skills</c>) или папку проекта (<c>.freehand/skills</c>).
/// </summary>
public static partial class SkillInstaller
{
    private static readonly HashSet<string> SkippedDirectoryNames = new(
        [".git", ".svn", ".hg", "node_modules", "bin", "obj", ".vs", ".idea", "__pycache__", ".venv", "venv"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> IgnoredTopMarkdownFiles = new(
        ["README.md", "LICENSE.md", "CHANGELOG.md", "CONTRIBUTING.md", "SECURITY.md", "CODE_OF_CONDUCT.md"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly HttpClient SharedHttpClient = CreateDefaultHttpClient();

    /// <summary>
    /// Разбирает строку источника GitHub в <see cref="GitHubSourceSpec"/>.
    /// Поддерживает <c>owner/repo</c>, <c>https://github.com/owner/repo[.git]</c>,
    /// <c>https://github.com/owner/repo/tree/branch[/subpath]</c>,
    /// <c>https://github.com/owner/repo/blob/branch/path/SKILL.md</c> и <c>git@github.com:owner/repo.git</c>.
    /// </summary>
    public static bool TryParseGitHubSource(string? rawInput, out GitHubSourceSpec? spec)
    {
        spec = null;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return false;
        }

        var trimmed = rawInput.Trim().Trim('"', '\'');
        if (trimmed.Length == 0)
        {
            return false;
        }

        // Если путь реально существует на локальном диске — это локальный источник, а не GitHub.
        if (Directory.Exists(trimmed) || File.Exists(trimmed))
        {
            return false;
        }

        // SSH-формат: git@github.com:owner/repo(.git)
        var sshMatch = GitHubSshRegex().Match(trimmed);
        if (sshMatch.Success)
        {
            var owner = sshMatch.Groups["owner"].Value;
            var repo = TrimGitSuffix(sshMatch.Groups["repo"].Value);
            if (IsValidGitHubSegment(owner) && IsValidGitHubSegment(repo))
            {
                spec = new GitHubSourceSpec(owner, repo);
                return true;
            }
        }

        // Короткий формат: owner/repo (без обратных слэшей, двоеточий и ведущих точек).
        if (!trimmed.Contains('\\') && !trimmed.Contains(':') && !trimmed.StartsWith('.') && !trimmed.StartsWith('/'))
        {
            var shortParts = trimmed.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (shortParts.Length == 2
                && !shortParts[0].Equals("github.com", StringComparison.OrdinalIgnoreCase)
                && IsValidGitHubSegment(shortParts[0])
                && IsValidGitHubSegment(TrimGitSuffix(shortParts[1])))
            {
                spec = new GitHubSourceSpec(shortParts[0], TrimGitSuffix(shortParts[1]));
                return true;
            }
        }

        // URL-формат: https://github.com/owner/repo[/tree|blob/branch[/subpath]] или github.com/owner/repo
        var candidateUrl = trimmed.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("www.github.com/", StringComparison.OrdinalIgnoreCase)
            ? "https://" + trimmed
            : trimmed;

        if (!Uri.TryCreate(candidateUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            && !uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.UnescapeDataString)
            .ToArray();
        if (segments.Length < 2)
        {
            return false;
        }

        var urlOwner = segments[0];
        var urlRepo = TrimGitSuffix(segments[1]);
        if (!IsValidGitHubSegment(urlOwner) || !IsValidGitHubSegment(urlRepo))
        {
            return false;
        }

        string? branch = null;
        string? subPath = null;
        if (segments.Length >= 4 && segments[2].Equals("tree", StringComparison.OrdinalIgnoreCase))
        {
            branch = segments[3];
            if (segments.Length > 4)
            {
                subPath = string.Join('/', segments[4..]);
            }
        }
        else if (segments.Length >= 4 && segments[2].Equals("blob", StringComparison.OrdinalIgnoreCase))
        {
            branch = segments[3];
            if (segments.Length > 5)
            {
                // Для ссылки на файл (/blob/main/skills/my-skill/SKILL.md) берём родительскую папку.
                subPath = string.Join('/', segments[4..^1]);
            }
        }

        spec = new GitHubSourceSpec(urlOwner, urlRepo, branch, subPath);
        return true;
    }

    /// <summary>
    /// Находит все скиллы (<c>SKILL.md</c> и frontmatter-<c>*.md</c>) в указанной локальной папке или GitHub-репозитории.
    /// Вызывающая сторона должна освободить возвращённый <see cref="SkillDiscoveryResult"/> после установки.
    /// </summary>
    public static async Task<SkillDiscoveryResult> DiscoverAsync(
        string sourceInput,
        string targetSkillsDirectory,
        HttpClient? httpClient = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceInput))
        {
            throw new ArgumentException("Укажите путь к локальной папке или ссылку на GitHub-репозиторий.", nameof(sourceInput));
        }

        var trimmed = sourceInput.Trim().Trim('"', '\'');

        // 1. Локальный файл (например, выбран напрямую SKILL.md) или локальная папка.
        if (File.Exists(trimmed))
        {
            var fileFull = Path.GetFullPath(trimmed);
            var parentDir = Path.GetDirectoryName(fileFull) ?? fileFull;
            var candidates = ScanDirectoryForSkills(parentDir, targetSkillsDirectory, singleFileOverride: fileFull);
            return new SkillDiscoveryResult(trimmed, fileFull, parentDir, candidates);
        }

        if (Directory.Exists(trimmed))
        {
            var dirFull = Path.GetFullPath(trimmed);
            var candidates = ScanDirectoryForSkills(dirFull, targetSkillsDirectory);
            return new SkillDiscoveryResult(trimmed, dirFull, dirFull, candidates);
        }

        // 2. GitHub-репозиторий.
        if (TryParseGitHubSource(trimmed, out var spec) && spec is not null)
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "freehand-skill-install-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempRoot);
            try
            {
                var repoRoot = await FetchGitHubRepositoryAsync(spec, tempRoot, httpClient, cancellationToken);
                var scanRoot = repoRoot;
                if (!string.IsNullOrWhiteSpace(spec.SubPath))
                {
                    var combined = Path.GetFullPath(Path.Combine(repoRoot, spec.SubPath.Replace('/', Path.DirectorySeparatorChar)));
                    var repoRootWithSep = EnsureTrailingSeparator(Path.GetFullPath(repoRoot));
                    if (!combined.StartsWith(repoRootWithSep, PathComparison) && !combined.Equals(Path.GetFullPath(repoRoot), PathComparison))
                    {
                        throw new InvalidOperationException($"Недопустимый подпуть в репозитории: {spec.SubPath}");
                    }

                    if (!Directory.Exists(combined))
                    {
                        throw new DirectoryNotFoundException($"Подкаталог «{spec.SubPath}» не найден в репозитории {spec.Owner}/{spec.Repo}.");
                    }

                    scanRoot = combined;
                }

                var candidates = ScanDirectoryForSkills(scanRoot, targetSkillsDirectory);
                var label = $"github.com/{spec.Owner}/{spec.Repo}"
                    + (spec.Branch is not null ? $" ({spec.Branch})" : string.Empty)
                    + (spec.SubPath is not null ? $" / {spec.SubPath}" : string.Empty);
                return new SkillDiscoveryResult(trimmed, label, scanRoot, candidates, tempDirectoryToCleanup: tempRoot);
            }
            catch
            {
                try
                {
                    if (Directory.Exists(tempRoot))
                    {
                        Directory.Delete(tempRoot, recursive: true);
                    }
                }
                catch
                {
                    // Игнорируем ошибку очистки временной папки.
                }

                throw;
            }
        }

        throw new ArgumentException(
            $"Источник «{trimmed}» не найден. Укажите существующую локальную папку или GitHub-репозиторий (например, owner/repo или https://github.com/owner/repo).",
            nameof(sourceInput));
    }

    /// <summary>Устанавливает выбранные скиллы в целевой каталог (<c>~/.freehand/skills</c> или <c>.freehand/skills</c>).</summary>
    public static SkillInstallResult Install(
        IEnumerable<DiscoveredSkillCandidate> candidates,
        string targetSkillsDirectory,
        bool overwriteExisting = true)
    {
        var fullTargetRoot = Path.GetFullPath(targetSkillsDirectory);
        Directory.CreateDirectory(fullTargetRoot);
        var targetRootWithSep = EnsureTrailingSeparator(fullTargetRoot);

        var installed = new List<string>();
        var updated = new List<string>();
        var skipped = new List<string>();

        foreach (var candidate in candidates)
        {
            var slug = SanitizeSlug(candidate.Slug);
            if (string.IsNullOrWhiteSpace(slug))
            {
                skipped.Add(candidate.Name);
                continue;
            }

            var destinationDir = Path.GetFullPath(Path.Combine(fullTargetRoot, slug));
            if (!destinationDir.StartsWith(targetRootWithSep, PathComparison))
            {
                throw new InvalidOperationException($"Недопустимое имя папки скилла: {slug}");
            }

            var existed = Directory.Exists(destinationDir);
            if (existed && !overwriteExisting)
            {
                skipped.Add(candidate.Name);
                continue;
            }

            if (!candidate.IsSingleFile
                && string.Equals(Path.GetFullPath(candidate.SourceDirectory), destinationDir, PathComparison))
            {
                // Источник и целевой каталог совпадают — копирование не требуется.
                skipped.Add(candidate.Name);
                continue;
            }

            if (existed)
            {
                Directory.Delete(destinationDir, recursive: true);
            }

            if (candidate.IsSingleFile)
            {
                Directory.CreateDirectory(destinationDir);
                File.Copy(candidate.SourceSkillFile, Path.Combine(destinationDir, "SKILL.md"), overwrite: true);
            }
            else
            {
                CopyDirectoryRecursive(candidate.SourceDirectory, destinationDir);
            }

            if (existed)
            {
                updated.Add(candidate.Name);
            }
            else
            {
                installed.Add(candidate.Name);
            }
        }

        return new SkillInstallResult(installed, updated, skipped, fullTargetRoot);
    }

    /// <summary>Сканирует локальный каталог и возвращает все найденные скиллы.</summary>
    public static IReadOnlyList<DiscoveredSkillCandidate> ScanDirectoryForSkills(
        string rootDirectory,
        string targetSkillsDirectory,
        string? singleFileOverride = null)
    {
        var fullRoot = Path.GetFullPath(rootDirectory);
        var fullTarget = Path.GetFullPath(targetSkillsDirectory);
        var found = new List<DiscoveredSkillCandidate>();
        var seenSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(singleFileOverride) && File.Exists(singleFileOverride))
        {
            var fileName = Path.GetFileName(singleFileOverride);
            var isStandardSkill = fileName.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase);
            var fallbackName = isStandardSkill
                ? Path.GetFileName(Path.GetDirectoryName(singleFileOverride)!)
                : Path.GetFileNameWithoutExtension(singleFileOverride);
            if (TryBuildCandidate(singleFileOverride, fullRoot, fullTarget, fallbackName, isSingleFile: !isStandardSkill, requireFrontmatter: !isStandardSkill, out var single)
                && single is not null)
            {
                found.Add(single);
            }

            return found;
        }

        // Рекурсивный обход дерева в поисках SKILL.md.
        var stack = new Stack<string>();
        stack.Push(fullRoot);

        while (stack.Count > 0)
        {
            var currentDir = stack.Pop();
            var skillFile = FindSkillMarkdownInDirectory(currentDir);
            if (skillFile is not null)
            {
                var dirName = Path.GetFileName(Path.TrimEndingDirectorySeparator(currentDir));
                if (TryBuildCandidate(skillFile, fullRoot, fullTarget, dirName, isSingleFile: false, requireFrontmatter: false, out var candidate)
                    && candidate is not null
                    && seenSlugs.Add(candidate.Slug))
                {
                    found.Add(candidate);
                }

                // Если SKILL.md найден в подпапке скилла (а не в самом корне сканируемого дерева), не углубляемся внутрь скилла.
                if (!string.Equals(currentDir, fullRoot, PathComparison))
                {
                    continue;
                }
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir).Order(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                var subName = Path.GetFileName(subDir);
                if (SkippedDirectoryNames.Contains(subName))
                {
                    continue;
                }

                // Пропускаем символические ссылки на внешние каталоги.
                var info = new DirectoryInfo(subDir);
                if (info.LinkTarget is not null)
                {
                    continue;
                }

                stack.Push(subDir);
            }

            // Прямые *.md с YAML frontmatter в папке skills/ (или в самом корне, если там сложены markdown-скиллы).
            var currentName = Path.GetFileName(Path.TrimEndingDirectorySeparator(currentDir));
            if (string.Equals(currentDir, fullRoot, PathComparison)
                || currentName.Equals("skills", StringComparison.OrdinalIgnoreCase))
            {
                IEnumerable<string> mdFiles;
                try
                {
                    mdFiles = Directory.EnumerateFiles(currentDir, "*.md").Order(StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (var mdFile in mdFiles)
                {
                    var fileName = Path.GetFileName(mdFile);
                    if (fileName.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)
                        || IgnoredTopMarkdownFiles.Contains(fileName))
                    {
                        continue;
                    }

                    var fallbackName = Path.GetFileNameWithoutExtension(mdFile);
                    if (TryBuildCandidate(mdFile, fullRoot, fullTarget, fallbackName, isSingleFile: true, requireFrontmatter: true, out var singleCandidate)
                        && singleCandidate is not null
                        && seenSlugs.Add(singleCandidate.Slug))
                    {
                        found.Add(singleCandidate);
                    }
                }
            }
        }

        found.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return found;
    }

    private static async Task<string> FetchGitHubRepositoryAsync(
        GitHubSourceSpec spec,
        string tempRoot,
        HttpClient? customHttpClient,
        CancellationToken cancellationToken)
    {
        var client = customHttpClient ?? SharedHttpClient;
        var branches = new List<string>();
        if (!string.IsNullOrWhiteSpace(spec.Branch))
        {
            branches.Add(spec.Branch);
        }
        else
        {
            var detected = await TryDetectDefaultBranchAsync(client, spec.Owner, spec.Repo, cancellationToken);
            if (!string.IsNullOrWhiteSpace(detected))
            {
                branches.Add(detected);
            }

            foreach (var fallback in new[] { "main", "master" })
            {
                if (!branches.Contains(fallback, StringComparer.OrdinalIgnoreCase))
                {
                    branches.Add(fallback);
                }
            }
        }

        Exception? lastHttpError = null;
        foreach (var branch in branches)
        {
            var zipUrl = $"https://codeload.github.com/{Uri.EscapeDataString(spec.Owner)}/{Uri.EscapeDataString(spec.Repo)}/zip/refs/heads/{Uri.EscapeDataString(branch)}";
            try
            {
                using var response = await client.GetAsync(zipUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    continue;
                }

                response.EnsureSuccessStatusCode();

                var zipPath = Path.Combine(tempRoot, "repo.zip");
                await using (var remoteStream = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var fileStream = File.Create(zipPath))
                {
                    await remoteStream.CopyToAsync(fileStream, cancellationToken);
                }

                var extractDir = Path.Combine(tempRoot, "extracted");
                ExtractZipSafely(zipPath, extractDir);

                var topDirs = Directory.GetDirectories(extractDir);
                return topDirs.Length == 1 ? topDirs[0] : extractDir;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastHttpError = ex;
            }
        }

        // Если это реальный запрос (не мок HttpClient в тестах), пробуем резервный git clone (для приватных репо с локальной авторизацией).
        if (customHttpClient is null)
        {
            var cloneDir = Path.Combine(tempRoot, "cloned");
            if (await TryGitCloneAsync(spec, cloneDir, cancellationToken))
            {
                return cloneDir;
            }
        }

        var detail = lastHttpError is not null ? $" ({lastHttpError.Message})" : string.Empty;
        throw new InvalidOperationException(
            $"Не удалось загрузить GitHub-репозиторий {spec.Owner}/{spec.Repo}{detail}. Проверьте URL, имя ветки или доступ к сети.");
    }

    private static async Task<string?> TryDetectDefaultBranchAsync(
        HttpClient client,
        string owner,
        string repo,
        CancellationToken cancellationToken)
    {
        try
        {
            var apiUrl = $"https://api.github.com/repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (doc.RootElement.TryGetProperty("default_branch", out var branchProp) && branchProp.ValueKind == JsonValueKind.String)
            {
                return branchProp.GetString();
            }
        }
        catch
        {
            // Ошибка GitHub API (например, rate limit) не критична — используем fallback main/master.
        }

        return null;
    }

    private static async Task<bool> TryGitCloneAsync(GitHubSourceSpec spec, string destinationDir, CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "git",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("clone");
            startInfo.ArgumentList.Add("--depth");
            startInfo.ArgumentList.Add("1");
            if (!string.IsNullOrWhiteSpace(spec.Branch))
            {
                startInfo.ArgumentList.Add("--branch");
                startInfo.ArgumentList.Add(spec.Branch);
            }

            startInfo.ArgumentList.Add($"https://github.com/{spec.Owner}/{spec.Repo}.git");
            startInfo.ArgumentList.Add(destinationDir);

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0 && Directory.Exists(destinationDir);
        }
        catch
        {
            return false;
        }
    }

    private static void ExtractZipSafely(string zipPath, string destinationDirectory)
    {
        var fullDestRoot = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(fullDestRoot);
        var rootWithSep = EnsureTrailingSeparator(fullDestRoot);

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName))
            {
                continue;
            }

            var targetPath = Path.GetFullPath(Path.Combine(fullDestRoot, entry.FullName));
            if (!targetPath.StartsWith(rootWithSep, PathComparison))
            {
                throw new InvalidOperationException($"Архив содержит небезопасный путь: {entry.FullName}");
            }

            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
            entry.ExtractToFile(targetPath, overwrite: true);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var filePath in Directory.EnumerateFiles(sourceDir))
        {
            var info = new FileInfo(filePath);
            if (info.LinkTarget is not null)
            {
                continue;
            }

            File.Copy(filePath, Path.Combine(destinationDir, info.Name), overwrite: true);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            var dirInfo = new DirectoryInfo(subDir);
            if (dirInfo.LinkTarget is not null || SkippedDirectoryNames.Contains(dirInfo.Name))
            {
                continue;
            }

            CopyDirectoryRecursive(subDir, Path.Combine(destinationDir, dirInfo.Name));
        }
    }

    private static string? FindSkillMarkdownInDirectory(string directory)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.md"))
            {
                if (Path.GetFileName(file).Equals("SKILL.md", StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static bool TryBuildCandidate(
        string skillFilePath,
        string scanRoot,
        string targetSkillsDirectory,
        string fallbackName,
        bool isSingleFile,
        bool requireFrontmatter,
        out DiscoveredSkillCandidate? candidate)
    {
        candidate = null;
        string raw;
        try
        {
            raw = File.ReadAllText(skillFilePath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        var normalized = raw.ReplaceLineEndings("\n");
        var hasFrontmatter = false;
        string? name = null;
        string? description = null;
        string? category = null;
        var tags = new List<string>();
        var bodyStartIndex = 0;

        if (normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            var end = normalized.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end >= 0)
            {
                hasFrontmatter = true;
                var frontmatter = normalized[4..end];
                var afterEnd = normalized.IndexOf('\n', end + 4);
                bodyStartIndex = afterEnd >= 0 ? afterEnd + 1 : normalized.Length;

                var lines = frontmatter.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith('#'))
                    {
                        continue;
                    }

                    var colon = line.IndexOf(':');
                    if (colon <= 0)
                    {
                        continue;
                    }

                    var key = line[..colon].Trim().ToLowerInvariant();
                    var val = line[(colon + 1)..].Trim().Trim('"', '\'');

                    if (key == "name" && !string.IsNullOrWhiteSpace(val))
                    {
                        name = val;
                    }
                    else if (key == "description")
                    {
                        if (val is "|" or ">" or "|-" or ">-")
                        {
                            var block = new List<string>();
                            while (i + 1 < lines.Length && (lines[i + 1].StartsWith(' ') || lines[i + 1].StartsWith('\t')))
                            {
                                i++;
                                block.Add(lines[i].Trim());
                            }

                            description = string.Join(' ', block).Trim();
                        }
                        else if (!string.IsNullOrWhiteSpace(val))
                        {
                            description = val;
                        }
                    }
                    else if (key == "category" && !string.IsNullOrWhiteSpace(val))
                    {
                        category = val;
                    }
                    else if (key == "tags" && !string.IsNullOrWhiteSpace(val))
                    {
                        var cleaned = val.Trim('[', ']');
                        foreach (var t in cleaned.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        {
                            var unquoted = t.Trim('"', '\'');
                            if (unquoted.Length > 0)
                            {
                                tags.Add(unquoted);
                            }
                        }
                    }
                }
            }
        }

        if (requireFrontmatter && (!hasFrontmatter || (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(description))))
        {
            return false;
        }

        var resolvedName = string.IsNullOrWhiteSpace(name) ? fallbackName : name.Trim();
        var slug = SanitizeSlug(resolvedName);
        if (string.IsNullOrWhiteSpace(slug))
        {
            slug = SanitizeSlug(fallbackName);
        }

        if (string.IsNullOrWhiteSpace(slug))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            var body = bodyStartIndex < normalized.Length ? normalized[bodyStartIndex..] : string.Empty;
            description = body
                .Split('\n')
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#') && !l.StartsWith("```", StringComparison.Ordinal))
                ?? "(без описания)";
        }

        if (description.Length > 240)
        {
            description = description[..239].TrimEnd() + "…";
        }

        var sourceDir = Path.GetDirectoryName(skillFilePath)!;
        var relative = Path.GetRelativePath(scanRoot, isSingleFile ? skillFilePath : sourceDir);
        if (relative == ".")
        {
            relative = Path.GetFileName(isSingleFile ? skillFilePath : sourceDir);
        }

        var alreadyInstalled = Directory.Exists(Path.Combine(targetSkillsDirectory, slug));
        candidate = new DiscoveredSkillCandidate(
            Name: resolvedName,
            Slug: slug,
            Description: description,
            Category: category,
            Tags: tags,
            SourceDirectory: sourceDir,
            SourceSkillFile: skillFilePath,
            RelativePath: relative,
            IsSingleFile: isSingleFile,
            AlreadyInstalled: alreadyInstalled);
        return true;
    }

    /// <summary>Приводит имя скилла к безопасному идентификатору каталога.</summary>
    public static string SanitizeSlug(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        var lastWasDash = false;
        foreach (var ch in value.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                lastWasDash = false;
            }
            else if ((ch is '-' or '_' or ' ' or '.') && sb.Length > 0 && !lastWasDash)
            {
                sb.Append('-');
                lastWasDash = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Freehand-SkillInstaller", "1.0"));
        return client;
    }

    private static string TrimGitSuffix(string repo) =>
        repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? repo[..^4] : repo;

    private static bool IsValidGitHubSegment(string segment) =>
        segment.Length > 0 && GitHubSegmentRegex().IsMatch(segment);

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    [GeneratedRegex(@"^git@github\.com:(?<owner>[A-Za-z0-9_.-]+)/(?<repo>[A-Za-z0-9_.-]+?)(?:\.git)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubSshRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]+$")]
    private static partial Regex GitHubSegmentRegex();
}
