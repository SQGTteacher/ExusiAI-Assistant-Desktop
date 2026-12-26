using System.Globalization;
using System.IO;

namespace ExusiAI.Plugin.ClassIsland;

internal enum BackupKind { Manual, External, BeforeImport, Partial, Legacy }

internal sealed record BackupEntry(string FullName, BackupKind Kind, DateTime? Created, ImportParts PreviousParts)
{
    public string Name => Path.GetFileName(FullName);
    public string Scope => string.Join("、", new[]
    {
        (ImportParts.Settings, "设置"), (ImportParts.Profiles, "课表"), (ImportParts.Config, "组件配置")
    }.Where(item => PreviousParts.HasFlag(item.Item1)).Select(item => item.Item2));

    public string Label => Kind switch
    {
        BackupKind.Manual => "手动备份",
        BackupKind.External => "外部备份",
        BackupKind.BeforeImport => "全部替换前",
        BackupKind.Partial => $"部分替换前（{Scope}）",
        _ => "其他备份"
    };

    public string Display => Created is { } date
        ? $"{date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}  ·  {Label}  ·  {Name[^8..]}"
        : Name;

    public static BackupEntry Parse(string path)
    {
        var name = Path.GetFileName(path);
        var parts = ImportParts.None;
        BackupEntry Legacy() => new(path, BackupKind.Legacy, null, ImportParts.None);
        const string partial = "ClassIsland-before-import-partial-";
        // Only generated names can suggest a replacement scope. Keep older snapshots selectable.
        if (name.Length <= 48) return Legacy();
        var prefix = name[..^48];
        BackupKind kind;
        if (prefix.Equals("ClassIsland-backup-", StringComparison.OrdinalIgnoreCase)) kind = BackupKind.Manual;
        else if (prefix.Equals("ClassIsland-backup-imported-", StringComparison.OrdinalIgnoreCase)) kind = BackupKind.External;
        else if (prefix.Equals("ClassIsland-before-import-", StringComparison.OrdinalIgnoreCase)) kind = BackupKind.BeforeImport;
        else if (prefix.StartsWith(partial, StringComparison.OrdinalIgnoreCase) && prefix.Length == partial.Length + 2 &&
                 prefix[^1] == '-' && prefix[^2] is >= '1' and <= '6')
        {
            kind = BackupKind.Partial;
            parts = (ImportParts)(prefix[^2] - '0');
        }
        else return Legacy();

        if (name[^33] != '-' || !Guid.TryParseExact(name[^32..], "N", out _) ||
            !DateTime.TryParseExact(name[^48..^33], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var created)) return Legacy();
        return new(path, kind, created, parts);
    }

    public bool Matches(BackupKind? kind, string query)
    {
        if (kind.HasValue && Kind != kind) return false;
        var term = query.Trim();
        return Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            Display.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            Label.Contains(term, StringComparison.OrdinalIgnoreCase);
    }
}
