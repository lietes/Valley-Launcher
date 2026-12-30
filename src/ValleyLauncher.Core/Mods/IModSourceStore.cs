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

public interface IModSourceReader
{
    IReadOnlyList<ModSourceRecord> Load();

    ModSourceRecord? Find(string? uniqueId);
}

public interface IModSourceStore : IModSourceReader
{
    string? LastError => null;

    /// <summary>Adds or replaces records by UniqueId.</summary>
    void Record(IEnumerable<ModSourceRecord> records);
}
