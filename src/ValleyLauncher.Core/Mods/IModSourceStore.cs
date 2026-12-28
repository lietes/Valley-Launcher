namespace ValleyLauncher.Core.Mods;

/// <summary>Where an installed mod folder came from (one archive may produce several folders).</summary>
public sealed record ModSourceRecord(
    string UniqueId,
    string GameDomain,
    long ModId,
    long FileId,
    string FileName,
    string FileVersion,
    string TargetFolder,
    DateTimeOffset InstalledAt);

public interface IModSourceStore
{
    string? LastError => null;

    IReadOnlyList<ModSourceRecord> Load();

    /// <summary>Adds or replaces records by UniqueId.</summary>
    void Record(IEnumerable<ModSourceRecord> records);

    ModSourceRecord? Find(string? uniqueId);
}
