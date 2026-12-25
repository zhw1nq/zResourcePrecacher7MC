namespace zResourcePrecacher7MC;

using System;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Plugins;
using zResourcePrecacher7MC.Commands;
using zResourcePrecacher7MC.Config;
using zResourcePrecacher7MC.Discord;
using zResourcePrecacher7MC.Events;
using zResourcePrecacher7MC.Reporting;
using zResourcePrecacher7MC.Services;
using zResourcePrecacher7MC.Vpk;

[PluginMetadata(Id = "zResourcePrecacher7MC", Version = "4.0.0", Name = "zResourcePrecacher7MC", Author = "vhming", Description = "")]
public partial class zResourcePrecacher7MCPlugin : BasePlugin
{
    private ServiceProvider? serviceProvider;
    private IDisposable? configChangeSubscription;

    public zResourcePrecacher7MCPlugin(ISwiftlyCore core) : base(core)
    {
    }

    public override void ConfigureSharedInterface(IInterfaceManager interfaceManager)
    {
    }

    public override void UseSharedInterface(IInterfaceManager interfaceManager)
    {
    }

    public override void Load(bool hotReload)
    {
        this.Core.Configuration
            .InitializeWithTemplate("config.jsonc", "template.jsonc")
            .Configure(builder =>
            {
                builder.AddJsonFile(
                    this.Core.Configuration.GetConfigPath("config.jsonc"),
                    optional: false,
                    reloadOnChange: true);
            });

        var services = new ServiceCollection();
        services.AddSwiftly(this.Core);
        services.AddOptionsWithValidateOnStart<PluginConfig>().BindConfiguration("zResourcePrecacher7MC");

        services.AddSingleton<IVpkArchiveReader, VpkArchiveReader>();
        services.AddSingleton<IPrecacheReporter, PrecacheReporter>();
        services.AddSingleton<IDiscordWebhookService, DiscordWebhookService>();
        services.AddSingleton<IPrecacheService, PrecacheService>();
        services.AddSingleton<ICdnSyncService, CdnSyncService>();

        services.AddSingleton<PrecacheEventListener>();
        services.AddSingleton<PrecacheCommands>();

        this.serviceProvider = services.BuildServiceProvider();

        var eventListener = this.serviceProvider.GetRequiredService<PrecacheEventListener>();
        var commands = this.serviceProvider.GetRequiredService<PrecacheCommands>();

        this.Core.Registrator.Register(eventListener);
        this.Core.Registrator.Register(commands);

        var precacheService = this.serviceProvider.GetRequiredService<IPrecacheService>();
        precacheService.Reload();

        var cdnSyncService = this.serviceProvider.GetRequiredService<ICdnSyncService>();
        cdnSyncService.Start();

        var configMonitor = this.serviceProvider.GetRequiredService<IOptionsMonitor<PluginConfig>>();
        this.configChangeSubscription = configMonitor.OnChange(_ =>
        {
            this.Core.Logger.LogInformation("Configuration reloaded. Re-indexing precache resources...");
            precacheService.Reload();
            cdnSyncService.TriggerSync("config-reload");
        });
    }

    public override void Unload()
    {
        this.configChangeSubscription?.Dispose();
        this.configChangeSubscription = null;

        this.serviceProvider?.Dispose();
        this.serviceProvider = null;
    }
}
