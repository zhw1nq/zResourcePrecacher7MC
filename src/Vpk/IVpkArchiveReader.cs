namespace zResourcePrecacher7MC.Vpk;

using System.Collections.Generic;

public interface IVpkArchiveReader
{
    IReadOnlyList<string> ReadResourcePaths(string vpkFilePath, ISet<string> allowedExtensions);
}
