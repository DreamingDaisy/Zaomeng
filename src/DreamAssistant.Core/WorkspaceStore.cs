using System.Text.Json;

namespace DreamAssistant.Core;

public sealed class WorkspaceStore(string directory, Catalog catalog)
{
    private readonly PlanValidator validator = new(catalog);
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public string FilePath => Path.Combine(DirectoryPath, "workspace.json");
    public string BackupPath => FilePath + ".bak";
    public string? RecoveryNotice { get; private set; }
    public IDisposable AcquireLease()
    {
        Directory.CreateDirectory(DirectoryPath);
        try { return new FileStream(Path.Combine(DirectoryPath, "workspace.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new IOException("此配置工作区已在另一个窗口打开，请使用已有窗口。", ex); }
    }
    public WorkspaceState Load()
    {
        if (!File.Exists(FilePath) && !File.Exists(BackupPath)) return WorkspaceState.Create(catalog);
        try { return ReadState(FilePath); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            if (!File.Exists(BackupPath)) throw new InvalidDataException("本地配置无法读取，已保留原文件。可关闭程序后检查 UserData 文件夹。", ex);
            var backup = ReadState(BackupPath);
            var damaged = FilePath + ".damaged-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
            if (File.Exists(FilePath)) File.Copy(FilePath, damaged, false);
            AtomicWrite(FilePath, backup, preserveBackup: false);
            RecoveryNotice = "已从上次备份恢复配置；原文件已另存，未丢弃。";
            return backup;
        }
    }
    private WorkspaceState ReadState(string path)
    {
        if (new FileInfo(path).Length > 5_000_000) throw new InvalidDataException("配置文件过大。");
        var state = JsonSerializer.Deserialize<WorkspaceState>(File.ReadAllText(path), JsonFormat.Options);
        if (state is not null) ConfigurationMigration.Upgrade(state, catalog);
        validator.RequireValid(state);
        return state!;
    }
    public void Save(WorkspaceState state)
    {
        validator.RequireValid(state);
        AtomicWrite(FilePath, state, preserveBackup: true);
    }
    private static void AtomicWrite(string path, WorkspaceState state, bool preserveBackup)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, state, JsonFormat.Options);
                if(stream.Length>5_000_000)throw new InvalidDataException("工作区配置超过 5 MB，原配置已保留。");
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path))
                File.Replace(temporary, path, preserveBackup ? path + ".bak" : null);
            else File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public void ExportPlan(RoutinePlan plan, string path)
    {
        validator.RequireValid(plan);
        if (string.Equals(Path.GetFullPath(path), FilePath, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFullPath(path), BackupPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("导出文件不能覆盖工作区配置或备份，请选择其他文件名。");
        File.WriteAllText(path, JsonSerializer.Serialize(plan, JsonFormat.Options));
    }
    public RoutinePlan ImportPlan(string path)
    {
        if (new FileInfo(path).Length > 1_000_000) throw new InvalidDataException("方案文件不能超过 1 MB。");
        var plan = JsonSerializer.Deserialize<RoutinePlan>(File.ReadAllText(path), JsonFormat.Options);
        if (plan is not null) ConfigurationMigration.Upgrade(plan);
        validator.RequireValid(plan);
        return plan!.Copy(plan.Name + (plan.Name.Length < 75 ? " · 导入" : ""));
    }
}
