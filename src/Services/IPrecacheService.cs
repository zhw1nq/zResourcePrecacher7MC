namespace zResourcePrecacher7MC.Services;

using SwiftlyS2.Shared.Events;

public interface IPrecacheService
{
    int PreparedResourceCount { get; }
    int ScannedPackageCount { get; }
    string CurrentMapName { get; }

    void Reload();
    void MarkPendingReload();
    void SetCurrentMap(string mapName);
    void ExecutePrecache(IOnPrecacheResourceEvent @event);
}
