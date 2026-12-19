namespace zResourcePrecacher7MC.Vpk;

using System.Collections.Generic;

public sealed record VpkResourceEntry(string Path, string Extension, long SizeBytes);

public interface IVpkArchiveReader
{
    IReadOnlyList<VpkResourceEntry> ReadResourceEntries(string vpkFilePath);
}
