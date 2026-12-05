namespace zResourcePrecacher7MC.Discord;

using System.Threading;
using System.Threading.Tasks;
using zResourcePrecacher7MC.Config;
using zResourcePrecacher7MC.Reporting;

public interface IDiscordWebhookService
{
    Task DispatchReportAsync(PrecacheReport report, DiscordConfig config, CancellationToken cancellationToken = default);
}
