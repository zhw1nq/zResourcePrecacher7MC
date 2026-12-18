namespace zResourcePrecacher7MC.Discord;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using zResourcePrecacher7MC.Config;
using zResourcePrecacher7MC.Reporting;

public sealed record CdnSyncPackageChange(string Name, string OldRevision, string NewRevision, string Status);

public sealed record CdnSyncReport(
    string Reason,
    string MetaUrl,
    int TotalPackages,
    IReadOnlyList<CdnSyncPackageChange> Changes,
    DateTimeOffset Timestamp);

public interface IDiscordWebhookService
{
    Task DispatchReportAsync(PrecacheReport report, DiscordConfig config, CancellationToken cancellationToken = default);
    Task DispatchCdnSyncAsync(CdnSyncReport report, DiscordConfig config, CancellationToken cancellationToken = default);
}
