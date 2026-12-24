#pragma warning disable MAAI001

using Microsoft.Agents.AI;

namespace Freehand.Agents;

/// <summary>
/// Файловое хранилище рабочей папки, которое видит только разрешённые папки. Путь вне списка, в том числе через
/// <c>..</c>, абсолютный или через ссылку, — <see cref="UnauthorizedAccessException"/> с текстом отказа.
/// Папка <c>.freehand</c> (память, скиллы, агенты и графы проекта) доступна только для чтения, пока она или её подпапка
/// не названа в списке явно: иначе агент мог бы изменить права и указания других агентов.
/// </summary>
/// <remarks>
/// Поиск по содержимому намеренно не переопределён: реализация базового класса обходит папки и читает файлы только через
/// <see cref="ListChildrenAsync"/> и <see cref="ReadAsync"/> этого класса, поэтому второй проверки границ не нужно.
/// </remarks>
public sealed class FolderLimitedFileStore : AgentFileStore
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private const string OwnFolder = ".freehand";

    private readonly string root;
    private readonly FileSystemAgentFileStore inner;

    /// <summary>Создаёт хранилище; пустой список папок — вся рабочая папка.</summary>
    /// <exception cref="InvalidOperationException">Папка из списка лежит вне рабочей папки или ведёт через ссылку.</exception>
    public FolderLimitedFileStore(string workingDirectory, IReadOnlyList<string> folders)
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

    private static bool IsInside(string path, string folder) =>
        path.Equals(folder, PathComparison)
        || path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, PathComparison);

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

    /// <summary>Границы для записи, правки и удаления: те же, что для чтения, но без папки <c>.freehand</c>.</summary>
    private string CheckWrite(string path)
    {
        var relative = this.Check(path);
        var full = Path.Combine(this.root, relative);
        var own = Path.Combine(this.root, OwnFolder);
        if (this.Folders.Any(folder => IsInside(folder, own) && IsInside(full, folder)))
        {
            return relative;
        }

        // Регистр не различаем нигде: на macOS .FREEHAND — та же папка.
        var top = relative.Split(Path.DirectorySeparatorChar)[0];
        if (top.Equals(OwnFolder, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException(
                $"«{path}» в папке {OwnFolder}: она доступна только для чтения, пока не названа в списке папок агента");
        }

        // .freehand::$INDEX_ALLOCATION на NTFS — та же папка под другим именем. Короткое имя (FREEHA~1) и точку в конце
        // приводит к настоящему имени сам Path.GetFullPath.
        if (OperatingSystem.IsWindows() && top.Contains(':'))
        {
            throw new UnauthorizedAccessException($"«{path}» — запись по имени с двоеточием запрещена");
        }

        return relative;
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
