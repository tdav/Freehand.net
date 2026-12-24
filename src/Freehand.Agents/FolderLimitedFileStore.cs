#pragma warning disable MAAI001

using Microsoft.Agents.AI;

namespace Freehand.Agents;

/// <summary>
/// Файловое хранилище рабочей папки, которое видит только разрешённые папки. Путь вне списка, в том числе через
/// <c>..</c>, абсолютный или через ссылку, — <see cref="UnauthorizedAccessException"/> с текстом отказа.
/// Папка <c>.freehand</c> (память, агенты и графы проекта) и папки скиллов доступны только для чтения, пока они или их
/// подпапка не названы в списке явно: иначе агент мог бы изменить права и указания других агентов.
/// </summary>
/// <remarks>
/// Поиск по содержимому намеренно не переопределён: реализация базового класса обходит папки и читает файлы только через
/// <see cref="ListChildrenAsync"/> и <see cref="ReadAsync"/> этого класса, поэтому второй проверки границ не нужно.
/// </remarks>
public sealed class FolderLimitedFileStore : AgentFileStore
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // Папки проекта, откуда приложение берёт указания агентам. Папки скиллов повторяют список в SkillRegistry.Discover
    // (Freehand.Core/Skills.cs; .freehand/skills входит в .freehand): новую папку там надо добавить и сюда.
    private static readonly string[] InstructionFolders = [".freehand", ".claude/skills", ".agents/skills"];

    private const int MaxLinks = 40;

    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

    private readonly string root;
    private readonly string[] readOnlyFolders;
    private readonly FileSystemAgentFileStore inner;

    /// <summary>Создаёт хранилище; пустой список папок — вся рабочая папка.</summary>
    /// <param name="workingDirectory">Рабочая папка.</param>
    /// <param name="folders">Разрешённые папки агента.</param>
    /// <param name="instructionDirectories">
    /// Другие папки, откуда приложение берёт указания агентам: скиллы из настроек, домашняя папка Freehand. Лежащие
    /// внутри рабочей закрыты для записи; сама рабочая папка не закрывается: тогда писать было бы некуда.
    /// </param>
    /// <exception cref="InvalidOperationException">Папка из списка лежит вне рабочей папки или ведёт через ссылку.</exception>
    public FolderLimitedFileStore(string workingDirectory, IReadOnlyList<string> folders, IReadOnlyList<string>? instructionDirectories = null)
    {
        this.root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingDirectory));
        var resolved = new List<string>();
        foreach (var folder in folders)
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder, this.root));
            if (!IsInside(full, this.root))
            {
                throw new InvalidOperationException($"Папка «{folder}» лежит вне рабочей папки — укажите папку внутри неё");
            }

            if (this.HasLink(full))
            {
                throw new InvalidOperationException($"Папка «{folder}» ведёт через ссылку — укажите настоящую папку внутри рабочей");
            }

            resolved.Add(full);
        }

        this.Folders = resolved.Count > 0 ? resolved : [this.root];
        this.readOnlyFolders = this.FindReadOnly(InstructionFolders.Concat(instructionDirectories ?? [])
            .Where(folder => !string.IsNullOrWhiteSpace(folder))
            .Select(folder => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder, this.root))));
        this.inner = new FileSystemAgentFileStore(this.root);
    }

    /// <summary>Полные пути разрешённых папок; без ограничений — одна рабочая папка.</summary>
    public IReadOnlyList<string> Folders { get; }

    /// <inheritdoc/>
    public override Task<string?> ReadAsync(string path, CancellationToken cancellationToken = default) =>
        this.inner.ReadAsync(this.Check(path), cancellationToken);

    /// <inheritdoc/>
    public override Task WriteAsync(string path, string content, CancellationToken cancellationToken = default) =>
        this.inner.WriteAsync(this.CheckWrite(path), content, cancellationToken);

    /// <inheritdoc/>
    public override Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default) =>
        this.inner.DeleteAsync(this.CheckWrite(path), cancellationToken);

    /// <inheritdoc/>
    public override Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default) =>
        this.inner.FileExistsAsync(this.Check(path), cancellationToken);

    /// <inheritdoc/>
    public override Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) =>
        this.inner.CreateDirectoryAsync(this.CheckWrite(path), cancellationToken);

    /// <summary>
    /// Список папки. Предок разрешённой папки (в том числе корень <c>""</c>) показывается, но в нём видны только
    /// разрешённые папки и путь к ним.
    /// </summary>
    public override async Task<IReadOnlyList<FileStoreEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory, this.root));
        var relative = full.Equals(this.root, PathComparison) ? string.Empty : Path.GetRelativePath(this.root, full);
        if (!IsInside(full, this.root) || !this.Folders.Any(folder => IsInside(folder, full)))
        {
            relative = this.Check(directory);
        }

        var children = await this.inner.ListChildrenAsync(relative, cancellationToken);
        return [.. children.Where(entry =>
        {
            var child = Path.Combine(full, entry.Name);
            return this.Folders.Any(folder => IsInside(child, folder) || IsInside(folder, child));
        })];
    }

    private static bool IsInside(string path, string folder) => IsInside(path, folder, PathComparison);

    private static bool IsInside(string path, string folder, StringComparison comparison) =>
        path.Equals(folder, comparison)
        || path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, comparison);

    /// <summary>
    /// Проверяет границы и возвращает уже нормализованный относительный путь: внутреннее хранилище открывает ровно тот
    /// путь, который проверен, а не разбирает исходную строку ещё раз по своим правилам.
    /// </summary>
    private string Check(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, this.root));
        if (!this.Folders.Any(folder => IsInside(full, folder)))
        {
            throw new UnauthorizedAccessException(
                $"путь «{path}» вне разрешённых папок: {string.Join(", ", this.Folders.Select(f => Path.GetRelativePath(this.root, f)))}");
        }

        if (this.HasLink(full))
        {
            throw new UnauthorizedAccessException($"путь «{path}» ведёт через ссылку");
        }

        // Windows снимает точку в конце имени при каждом разборе пути: «.freehand..» здесь ещё чужое имя, а на диске уже
        // .freehand. Имён с точкой или пробелом в конце у обычных файлов там не бывает.
        var relative = Path.GetRelativePath(this.root, full);
        if (OperatingSystem.IsWindows() && relative != "." && relative.Split(Path.DirectorySeparatorChar).Any(name => name.EndsWith('.') || name.EndsWith(' ')))
        {
            throw new UnauthorizedAccessException($"в пути «{path}» есть имя с точкой или пробелом в конце");
        }

        return relative;
    }

    /// <summary>Границы для записи, правки и удаления: те же, что для чтения, но без <see cref="readOnlyFolders"/>.</summary>
    private string CheckWrite(string path)
    {
        var relative = this.Check(path);

        // .freehand::$INDEX_ALLOCATION на NTFS — та же папка под другим именем. Короткое имя (FREEHA~1) приводит к
        // настоящему сам Path.GetFullPath.
        if (OperatingSystem.IsWindows() && relative.Contains(':'))
        {
            throw new UnauthorizedAccessException($"«{path}» — запись по имени с двоеточием запрещена");
        }

        // Регистр не различаем нигде: на macOS .FREEHAND — та же папка.
        var full = Path.Combine(this.root, relative);
        var closed = this.readOnlyFolders.FirstOrDefault(folder => IsInside(full, folder, StringComparison.OrdinalIgnoreCase));
        if (closed is not null && !this.Folders.Any(named => IsInside(full, named)
            && this.readOnlyFolders.Any(folder => IsInside(named, folder, StringComparison.OrdinalIgnoreCase))))
        {
            throw new UnauthorizedAccessException(
                $"«{path}» в папке {Path.GetRelativePath(this.root, closed)}: она доступна только для чтения, пока не названа в списке папок агента");
        }

        return relative;
    }

    /// <summary>
    /// Что закрыто для записи внутри рабочей папки: сами папки и всё, куда ведут ссылки на них и из них. Запись через
    /// ссылку отклоняется и так, но файл скилла можно подменить и по его настоящему пути.
    /// </summary>
    private string[] FindReadOnly(IEnumerable<string> folders)
    {
        var links = MaxLinks;
        var realRoot = RealPath(this.root, ref links);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        foreach (var folder in folders)
        {
            pending.Enqueue(folder);

            // Папка вне рабочей сама не закрывается, но её скилл может быть ссылкой внутрь проекта. Смотрим один уровень:
            // скиллы и агенты лежат прямо в своих папках, а обходить чужое дерево целиком незачем.
            links = MaxLinks;
            var outside = RealPath(folder, ref links);
            if (!IsInside(outside, realRoot) && Directory.Exists(outside))
            {
                foreach (var entry in new DirectoryInfo(outside).EnumerateFileSystemInfos("*", AllEntries).Where(e => e.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                {
                    pending.Enqueue(entry.FullName);
                }
            }
        }

        while (pending.TryDequeue(out var path))
        {
            // Рабочая папка сама может быть открыта через ссылку: настоящий путь переводится обратно в её имя.
            links = MaxLinks;
            var real = RealPath(path, ref links);
            string[] candidates = IsInside(real, realRoot) ? [path, Path.GetFullPath(Path.GetRelativePath(realRoot, real), this.root)] : [path];
            foreach (var candidate in candidates.Where(c => IsInside(c, this.root) && c.Length > this.root.Length && found.Add(c)))
            {
                if (!Directory.Exists(candidate) || this.HasLink(candidate))
                {
                    continue;   // содержимое ссылки обходится по настоящему пути
                }

                foreach (var entry in new DirectoryInfo(candidate).EnumerateFileSystemInfos("*", AllEntries))
                {
                    // Обычные вложенные папки только обходятся: их уже закрывает родитель.
                    if (entry is DirectoryInfo || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        pending.Enqueue(entry.FullName);
                    }
                }
            }
        }

        return [.. found];
    }

    /// <summary>
    /// Путь без ссылок в любой его части. Битая ссылка остаётся как есть; <paramref name="links"/> ограничивает число
    /// переходов: ссылки чужого проекта могут вести друг через друга по кругу.
    /// </summary>
    private static string RealPath(string path, ref int links)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null)
        {
            return path;
        }

        var self = Path.Combine(RealPath(parent, ref links), Path.GetFileName(path));
        try
        {
            var target = File.ResolveLinkTarget(self, returnFinalTarget: true)?.FullName;
            return target is null || target.Equals(self, PathComparison) || links-- <= 0
                ? self
                : RealPath(Path.TrimEndingDirectorySeparator(target), ref links);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return self;
        }
    }

    /// <summary>Есть ли ссылка (символическая или junction) между рабочей папкой и путём. Сама рабочая папка — выбор пользователя.</summary>
    private bool HasLink(string full)
    {
        for (var path = full; path is not null && path.Length > this.root.Length; path = Path.GetDirectoryName(path))
        {
            // У несуществующего пути Attributes = -1: все биты стоят, поэтому сначала проверка существования.
            var attributes = new FileInfo(path).Attributes;
            if ((int)attributes != -1 && attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }
        }

        return false;
    }
}
