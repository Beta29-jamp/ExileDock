using System.Text.Json;

namespace ExileCore.Core.Updates;

public sealed record UpdateEvent(DateTimeOffset At, string Status, string Detail);
public sealed record UpdateState(string Active = RuntimeStore.Bundled, string Previous = RuntimeStore.Bundled,
    string? Pending = null, bool Trial = false, string? Staging = null, UpdateEvent[]? Events = null);
public sealed record RuntimeSelection(string Id, string Path, string? Notice = null);
public delegate Task RuntimeHealth(VerifiedRuntime runtime, CancellationToken token);

public sealed class RuntimeStore(string root, string dataRoot, string bundled, RuntimeBundlePolicy policy, string appVersion)
{
    public const string Bundled = "bundled";
    private readonly string _root = Path.GetFullPath(root);
    private string StatePath => Path.Combine(_root, "active.json");
    public string BackupDirectory => Path.Combine(_root, "backups");
    private string Versions => Path.Combine(_root, "versions");

    public UpdateState Read()
    {
        if (!File.Exists(StatePath)) return new();
        RuntimeBundle.NoLink(_root);
        RuntimeBundle.NoLink(StatePath);
        if (new FileInfo(StatePath).Length > 512 * 1024) throw new InvalidDataException("Журнал обновлений слишком большой.");
        var state = JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(StatePath)) ??
            throw new InvalidDataException("Пустой журнал обновлений.");
        if (!ValidId(state.Active) || !ValidId(state.Previous) || state.Pending is not null && !ValidId(state.Pending) ||
            state.Staging is not null && !Guid.TryParseExact(state.Staging, "N", out _))
            throw new InvalidDataException("Некорректная ссылка на версию runtime.");
        return state;
    }

    public IReadOnlyList<string> Installed()
    {
        if (!Directory.Exists(Versions)) return [Bundled];
        RuntimeBundle.NoLink(_root);
        RuntimeBundle.NoLink(Versions);
        return new[] { Bundled }.Concat(Directory.EnumerateDirectories(Versions).Select(Path.GetFileName)
            .OfType<string>().Where(RuntimeBundle.IsHash).Order()).ToArray();
    }

    public async Task<string> StageAsync(string archive, RuntimeHealth health, IProgress<int>? progress, CancellationToken token)
    {
        using var held = Lock();
        var state = Read();
        if (state.Pending is not null || state.Trial)
            throw new InvalidOperationException("Завершите запланированное переключение перезапуском.");
        var id = Guid.NewGuid().ToString("N");
        var parent = DirectoryUnder("staging");
        var target = Path.Combine(parent, id);
        state = Record(state with { Staging = id }, "Изоляция", "Проверка локального архива.");
        try
        {
            var verified = await RuntimeBundle.ExtractAsync(archive, target, policy, progress, token).ConfigureAwait(false);
            state = Record(state, "Целостность", "Манифест подтверждён, контрольные суммы файлов совпали.");
            await health(verified, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            state = Record(state, "Проверка PoB2", "Расчётные адаптеры подтвердили совместимость.");
            var versions = DirectoryUnder("versions");
            var installed = Path.Combine(versions, verified.Id);
            if (!Directory.Exists(installed)) Directory.Move(target, installed);
            else await RuntimeBundle.VerifyInstalledAsync(installed, verified.Id, policy, token).ConfigureAwait(false);
            Record(state with { Staging = null }, "Готов", verified.Id);
            return verified.Id;
        }
        catch (Exception ex)
        {
            Record(state with { Staging = null }, ex is OperationCanceledException ? "Отменено" : "Отклонён", ex.Message);
            throw;
        }
        finally
        {
            try
            {
                if (Directory.Exists(target))
                {
                    RuntimeBundle.NoLink(target);
                    Directory.Delete(target, recursive: true);
                }
            }
            catch (Exception ex) when (Recoverable(ex)) { AppPaths.Log("update staging cleanup: " + ex.Message); }
        }
    }

    public async Task<string> ScheduleAsync(string target, CancellationToken token)
    {
        if (!ValidId(target)) throw new InvalidDataException("Некорректная версия.");
        using var held = Lock();
        var state = Read();
        if (state.Trial || state.Pending is not null) throw new InvalidOperationException("Переключение уже запланировано.");
        if (target == state.Active) throw new InvalidOperationException("Выбранный набор уже активен.");
        if (target != Bundled) await VerifyAsync(target, token).ConfigureAwait(false);
        var backup = await BackupAsync(state, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        Record(state with { Pending = target }, "Запланирован", $"Резервная копия {backup}. Следующий запуск проверит {target}.");
        return backup;
    }

    public async Task<RuntimeSelection> StartAsync(RuntimeHealth health, CancellationToken token)
    {
        if (!File.Exists(StatePath)) return new(Bundled, bundled);
        using var held = Lock();
        UpdateState state;
        try { state = Read(); }
        catch (Exception ex) when (Recoverable(ex))
        {
            AppPaths.Log("runtime update state: " + ex.Message);
            return new(Bundled, bundled, "Журнал не читается. Запущен комплект из дистрибутива.");
        }

        if (state.Trial)
            state = Record(state with { Trial = false, Pending = null }, "Восстановление",
                "Предыдущий запуск прервался во время проверки. Рабочая версия сохранена.");
        if (state.Staging is not null)
            state = Record(state with { Staging = null }, "Восстановление",
                "Прерванный импорт отброшен. Его временные файлы остаются в каталоге staging.");

        string? notice = null;
        if (state.Pending is { } pending)
        {
            state = Record(state with { Trial = true }, "Пробный запуск", pending);
            try
            {
                var candidate = pending == Bundled
                    ? new VerifiedRuntime(Bundled, policy.Compatibility, bundled)
                    : await VerifyAsync(pending, token).ConfigureAwait(false);
                var backup = await BackupAsync(state, token).ConfigureAwait(false);
                state = Record(state, "Резервная копия", backup);
                await health(candidate, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                Record(state with { Active = pending, Previous = state.Active, Pending = null, Trial = false },
                    "Активирован", pending);
                return new(candidate.Id, candidate.Path);
            }
            catch (Exception ex) when (Recoverable(ex) || ex is TimeoutException or OperationCanceledException)
            {
                notice = "Проверка новой версии завершилась ошибкой. Возвращён прежний runtime.";
                state = Record(state with { Pending = null, Trial = false }, "Откат", ex.Message);
            }
        }

        if (state.Active == Bundled) return new(Bundled, bundled, notice);
        try
        {
            var active = await VerifyAsync(state.Active, token).ConfigureAwait(false);
            return new(active.Id, active.Path, notice);
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            Record(state with { Active = Bundled, Previous = Bundled }, "Откат", ex.Message);
            return new(Bundled, bundled, "Активный runtime повреждён. Запущен комплект из дистрибутива.");
        }
    }

    public async Task<string> CreateBackupAsync(CancellationToken token)
    {
        using var held = Lock();
        var state = Read();
        var id = await BackupAsync(state, token).ConfigureAwait(false);
        Record(state, "Резервная копия", id);
        return id;
    }

    public async Task<string> RestoreCopyAsync(string id, string directory, CancellationToken token)
    {
        using var held = Lock();
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Некорректный ID резервной копии.");
        return await UpdateBackup.RestoreAsync(Path.Combine(BackupDirectory, id), directory, token).ConfigureAwait(false);
    }

    private async Task<string> BackupAsync(UpdateState state, CancellationToken token)
    {
        var backups = DirectoryUnder("backups");
        return await UpdateBackup.CreateAsync(backups, dataRoot, state.Active, appVersion, token).ConfigureAwait(false);
    }

    private Task<VerifiedRuntime> VerifyAsync(string id, CancellationToken token)
    {
        RuntimeBundle.NoLink(Versions);
        return RuntimeBundle.VerifyInstalledAsync(Path.Combine(Versions, id), id, policy, token);
    }

    private string DirectoryUnder(string name)
    {
        RuntimeBundle.NoLink(_root);
        var path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        RuntimeBundle.NoLink(path);
        return path;
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(_root);
        RuntimeBundle.NoLink(_root);
        var file = Path.Combine(_root, "operation.lock");
        if (File.Exists(file)) RuntimeBundle.NoLink(file);
        return new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private UpdateState Record(UpdateState state, string status, string text)
    {
        var safeText = text.Length > 1500 ? text[..1500] : text;
        state = state with { Events = (state.Events ?? []).Prepend(new UpdateEvent(DateTimeOffset.Now, status, safeText)).Take(40).ToArray() };
        if (File.Exists(StatePath)) RuntimeBundle.NoLink(StatePath);
        AppPaths.WriteJsonFile(StatePath, JsonSerializer.Serialize(state));
        return state;
    }

    private static bool ValidId(string? value) => value == Bundled ||
        (RuntimeBundle.IsHash(value) && value == value!.ToUpperInvariant());
    private static bool Recoverable(Exception ex) => ex is IOException or InvalidDataException or UnauthorizedAccessException or
        JsonException or InvalidOperationException or System.Security.Cryptography.CryptographicException or ArgumentException;
}
