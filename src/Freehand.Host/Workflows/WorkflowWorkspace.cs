using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Freehand.Core.Workflows;
using static Freehand.Agents.Host.WorkflowStore;

namespace Freehand.Agents.Host;

internal sealed record PreparedFile(string Path, string Before, string Content);
internal sealed record PreparedWork(PreparedFile[] Files, string[] Summaries);
internal sealed record ExecutionEvidence(string Output, bool Passed);

/// <summary>Model tools can only read scoped text. The sole writer applies reviewed, versioned proposals.</summary>
internal sealed class WorkflowWorkspace(string root)
{
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".freehand", ".worktrees", ".vs", "bin", "obj", "node_modules", "TestResults",
        "appsettings.Local.json", "credentials.json", "secrets.json", "id_rsa", "id_ed25519"
    };
    internal static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly string directory = Path.GetFullPath(root);

    private static bool Allowed(string name) =>
        !Excluded.Contains(name) && !name.StartsWith(".env", StringComparison.OrdinalIgnoreCase)
        && !name.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".key", StringComparison.OrdinalIgnoreCase)
        && !name.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase);

    internal string Resolve(string path)
    {
        if (Path.IsPathRooted(path) || path.Contains(':') || string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Требуется относительный путь проекта.");
        var full = directory;
        foreach (var name in path.Replace('\\', '/').Split('/'))
        {
            if (name is "" or "." or ".." || !Allowed(name) || name.TrimEnd(' ', '.') != name)
                throw new ArgumentException($"Недопустимый компонент пути {name}.");
            full = Path.Combine(full, name);
            if (new FileInfo(full).LinkTarget != null || new DirectoryInfo(full).LinkTarget != null ||
                (Path.Exists(full) && File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint)))
                throw new ArgumentException("Ссылки за пределы рабочей копии не поддерживаются.");
        }
        return full;
    }

    internal string Key(string path) => Path.GetRelativePath(directory, Resolve(path)).Replace('\\', '/');

    internal IEnumerable<string> Files()
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.TryPop(out var dir))
        {
            foreach (var file in Directory.EnumerateFileSystemEntries(dir))
            {
                if (!Allowed(Path.GetFileName(file))) continue;
                var attrs = File.GetAttributes(file);
                if (attrs.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (attrs.HasFlag(FileAttributes.Directory)) pending.Push(file);
                else yield return Path.GetRelativePath(directory, file).Replace('\\', '/');
            }
        }
    }

    internal string Read(string path, int offset = 0)
    {
        var full = Resolve(path);
        if (new FileInfo(full).Length > 8_000_000) throw new InvalidDataException("Файл слишком велик для чтения как текст.");
        var text = File.ReadAllText(full);
        if (text.Contains('\0')) throw new InvalidDataException("Двоичный файл.");
        return Slice(text, offset);
    }

    internal static string Slice(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        int end = Math.Min(offset + 6000, text.Length);
        return text[offset..end] + (end < text.Length ? $"\n[следующая позиция {end} из {text.Length}]" : "");
    }

    internal static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal string Version(string file)
    {
        var path = Resolve(file);
        if (!File.Exists(path)) return "-";
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal string Manifest() => Hash(string.Join("\n", Files().Order(Paths).Select(f => f + "\0" + Version(f))));

    internal async Task<PreparedWork> PrepareAsync(WorkflowStore store, WorkflowRun run, ImplementationPlan plan, int limit,
        Func<WorkItem, IReadOnlyDictionary<string, PreparedFile>, CancellationToken, Task<WorkResult>> execute, CancellationToken ct)
    {
        var remaining = plan.Tasks.ToList();
        var running = new Dictionary<WorkItem, Task<WorkResult>>();
        var done = new Dictionary<string, WorkResult>();
        var files = new Dictionary<string, PreparedFile>(Paths);
        var bases = new Dictionary<string, string>(Paths);
        var failures = new List<Exception>();
        foreach (var f in plan.Tasks.SelectMany(t => t.Files)) bases.TryAdd(Key(f), Version(f));

        async Task<WorkResult> Run(WorkItem task, Dictionary<string, PreparedFile> overlay)
        {
            var op = $"{run.Versions[6]}/{task.Id}/" + Hash(string.Join("\n", task.Files.Select(f => bases[Key(f)]))
                + WorkflowDocument.Encode(overlay) + run.Feedback);
            using (var db = store.Open())
            using (var cmd = Sql(db, "SELECT result FROM wf_work WHERE run=$p0 AND operation=$p1", run.Id, op))
                if (cmd.ExecuteScalar() is string cached) return WorkflowDocument.Parse<WorkResult>(cached);
            var result = await execute(task, overlay, ct);
            var allowed = task.Files.Select(Key).ToHashSet(Paths);
            if (result.Changes.Any(c => c == null || !allowed.Remove(Key(c.Path)) || c.Content.Contains('\0')))
                throw new InvalidDataException($"Задание {task.Id} вышло за список разрешённых файлов или повторило путь.");
            foreach (var f in task.Files)
                if (Version(f) != bases[Key(f)]) throw new IOException($"Внешнее изменение {f}. Обновите задание.");
            using var connection = store.Open();
            using var save = Sql(connection, "INSERT INTO wf_work VALUES($p0,$p1,$p2)", run.Id, op, WorkflowDocument.Encode(result));
            save.ExecuteNonQuery();
            return result;
        }

        while (remaining.Count > 0 || running.Count > 0)
        {
            foreach (var task in remaining.ToArray())
            {
                if (running.Count >= limit || ct.IsCancellationRequested) break;
                if (!task.DependsOn.All(done.ContainsKey)) continue;
                var active = running.Keys.SelectMany(other => other.Files).Select(Key);
                if (active.Any(a => task.Files.Select(Key).Any(b => Paths.Equals(a, b) ||
                    a.StartsWith(b + "/", StringComparison.OrdinalIgnoreCase) || b.StartsWith(a + "/", StringComparison.OrdinalIgnoreCase)))) continue;
                remaining.Remove(task);
                running[task] = Run(task, new(files, Paths));
            }
            if (running.Count == 0) break;
            var finished = await Task.WhenAny(running.Values);
            var owner = running.First(p => p.Value == finished).Key;
            running.Remove(owner);
            try
            {
                var result = await finished;
                done.Add(owner.Id, result);
                foreach (var change in result.Changes)
                {
                    var key = Key(change.Path);
                    files[key] = new(key, bases[key], change.Content);
                }
            }
            catch (Exception ex) { failures.Add(ex); }
        }
        ct.ThrowIfCancellationRequested();
        if (failures.Count > 0) throw new InvalidOperationException(string.Join('\n', failures.Select(f => f.Message)));
        if (remaining.Count != 0) throw new InvalidOperationException("Есть зависимые задания без результата.");
        return new(files.Values.ToArray(), plan.Tasks.Select(t => t.Id + ": " + done[t.Id].Summary).ToArray());
    }

    internal void Apply(WorkflowStore store, WorkflowRun run, PreparedWork work, CancellationToken ct)
    {
        using var writer = store.Lock("project-" + Hash(OperatingSystem.IsWindows() ? directory.ToUpperInvariant() : directory));
        string Operation(PreparedFile file) => run.Versions[6] + "/" + file.Path + "/" + file.Before + "/" + Hash(file.Content);
        // Detect all pre-existing conflicts before publishing any file. Recheck at each
        // replacement because external editors are not bound by our project lock.
        using (var connection = store.Open())
        {
            foreach (var file in work.Files)
            {
                ct.ThrowIfCancellationRequested();
                using var lookup = Sql(connection, "SELECT done FROM wf_effects WHERE run=$p0 AND operation=$p1", run.Id, Operation(file));
                var previous = lookup.ExecuteScalar();
                var actual = Version(file.Path);
                if (Directory.Exists(Resolve(file.Path)) ||
                    (actual != file.Before && (previous == null || actual != Hash(file.Content))) ||
                    (previous is 1L && actual != Hash(file.Content))) throw Conflict(file.Path);
            }
        }
        foreach (var file in work.Files)
        {
            ct.ThrowIfCancellationRequested();
            string op = Operation(file);
            string actual = Version(file.Path), after = Hash(file.Content);
            using var db = store.Open();
            using var lookup = Sql(db, "SELECT done FROM wf_effects WHERE run=$p0 AND operation=$p1", run.Id, op);
            var previous = lookup.ExecuteScalar();
            if (previous is null)
            {
                if (actual != file.Before) throw Conflict(file.Path);
                using var start = Sql(db, "INSERT INTO wf_effects VALUES($p0,$p1,$p2,$p3,0)", run.Id, op, file.Before, after);
                start.ExecuteNonQuery();
            }
            if (actual != after)
            {
                if (actual != file.Before || previous is long and 1L) throw Conflict(file.Path);
                var full = Resolve(file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, file.Content, new UTF8Encoding(false));
                    if (!OperatingSystem.IsWindows() && File.Exists(full)) File.SetUnixFileMode(temporary, File.GetUnixFileMode(full));
                    if (Version(file.Path) != file.Before) throw Conflict(file.Path);
                    File.Move(temporary, full, overwrite: file.Before != "-");
                }
                finally { File.Delete(temporary); }
            }
            if (Version(file.Path) != after) throw Conflict(file.Path);
            using var finish = Sql(db, "UPDATE wf_effects SET done=1 WHERE run=$p0 AND operation=$p1", run.Id, op);
            finish.ExecuteNonQuery();
        }
    }

    private static IOException Conflict(string path) => new($"Конфликт {path}. Сохранены предложение и текущий файл. Верните задание на доработку.");

    // Only fixed invocations are allowed. No arguments from agent messages enter a shell.
    internal static bool Runnable(string check) => check is "dotnet test" or "dotnet build" or "npm test" or "python -m pytest";

    internal async Task<ExecutionEvidence> VerifyAsync(ImplementationPlan plan, string baseline, CancellationToken ct)
    {
        var commands = plan.Tasks.Select(t => t.Check).Where(Runnable).Distinct().ToArray();
        if (commands.Length == 0) return new("Для этого плана доступны проверки чтением файлов. Запуск тестов не подтверждён.", true);
        var temp = Directory.CreateTempSubdirectory("freehand-check-");
        try
        {
            if (Path.GetRelativePath(directory, temp.FullName) is var relative &&
                !Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("Для проверки нужен временный каталог вне выбранного проекта.");
            foreach (var file in Files())
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(temp.FullName, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(Resolve(file), path);
            }
            var copied = new WorkflowWorkspace(temp.FullName).Manifest();
            if (copied != baseline)
                throw new IOException("Состав или содержимое временной копии отличается от принятой версии. Команды не запущены.");
            var results = new List<string>
            {
                $"Проверка Freehand перед запуском. Версия рабочего проекта по путям и SHA256 файлов: {baseline}.\n" +
                $"Версия временной копии по тем же путям и SHA256 файлов: {copied}. Совпадение проверено программно.\n" +
                "Команды выполняются из корня этой копии. Сборочные каталоги и служебные данные исключены."
            };
            var passed = true;
            foreach (var command in commands)
            {
                // npm.cmd is a batch file on Windows. Use a fixed command rather than
                // passing text supplied by the model to the command interpreter.
                var parts = command == "npm test" && OperatingSystem.IsWindows()
                    ? new[] { Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d", "/c", "npm.cmd", "test" }
                    : command.Split(' ');
                var info = new ProcessStartInfo(parts[0])
                {
                    WorkingDirectory = temp.FullName,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                foreach (var arg in parts.Skip(1)) info.ArgumentList.Add(arg);
                foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("FREEHAND_", StringComparison.OrdinalIgnoreCase)
                    || k.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) || k.Contains("API_KEY", StringComparison.OrdinalIgnoreCase)).ToArray())
                    info.Environment.Remove(key);
                using var process = Process.Start(info) ?? throw new IOException("Не удалось запустить проверку.");
                var stdout = ReadTailAsync(process.StandardOutput, ct);
                var stderr = ReadTailAsync(process.StandardError, ct);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                try { await process.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException)
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    throw;
                }
                var output = await stdout + "\n" + await stderr;
                passed &= process.ExitCode == 0;
                results.Add($"{command} · код {process.ExitCode}\n{output[Math.Max(0, output.Length - 6000)..]}");
            }
            return new(string.Join("\n", results), passed);
        }
        finally { temp.Delete(recursive: true); }
    }

    private static async Task<string> ReadTailAsync(StreamReader reader, CancellationToken ct)
    {
        var buffer = new char[4096];
        var tail = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), ct)) != 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > 6000) tail.Remove(0, tail.Length - 6000);
        }
        return tail.ToString();
    }
}
