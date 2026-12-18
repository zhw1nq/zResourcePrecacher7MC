namespace zResourcePrecacher7MC.Events;

using SwiftlyS2.Shared.Events;
using zResourcePrecacher7MC.Services;

public sealed class PrecacheEventListener
{
    private readonly IPrecacheService precacheService;
    private readonly ICdnSyncService cdnSyncService;

    public PrecacheEventListener(IPrecacheService precacheService, ICdnSyncService cdnSyncService)
    {
        this.precacheService = precacheService;
        this.cdnSyncService = cdnSyncService;
    }

    [EventListener<EventDelegates.OnPrecacheResource>]
    public void OnPrecacheResource(IOnPrecacheResourceEvent @event)
    {
        this.precacheService.ExecutePrecache(@event);
    }

    [EventListener<EventDelegates.OnMapLoad>]
    public void OnMapLoad(IOnMapLoadEvent @event)
    {
        this.precacheService.SetCurrentMap(@event.MapName);
        this.cdnSyncService.TriggerSync("map-load");
    }
}
