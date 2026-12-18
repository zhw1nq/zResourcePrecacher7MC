namespace zResourcePrecacher7MC.Commands;

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using SwiftlyS2.Shared;
using SwiftlyS2.Shared.Commands;
using SwiftlyS2.Shared.Translation;
using zResourcePrecacher7MC.Config;
using zResourcePrecacher7MC.Discord;
using zResourcePrecacher7MC.Reporting;
using zResourcePrecacher7MC.Services;

public sealed class PrecacheCommands
{
    private readonly ISwiftlyCore core;
    private readonly IPrecacheService precacheService;
    private readonly ICdnSyncService cdnSyncService;
    private readonly IDiscordWebhookService discordService;
    private readonly IOptionsMonitor<PluginConfig> configMonitor;

    public PrecacheCommands(
        ISwiftlyCore core,
        IPrecacheService precacheService,
        ICdnSyncService cdnSyncService,
        IDiscordWebhookService discordService,
        IOptionsMonitor<PluginConfig> configMonitor)
    {
        this.core = core;
        this.precacheService = precacheService;
        this.cdnSyncService = cdnSyncService;
        this.discordService = discordService;
        this.configMonitor = configMonitor;
    }

    [Command("precache_reload", false, "admin.precache.reload", "Reloads zResourcePrecacher7MC configuration and resources")]
    [CommandAlias("resprecache_reload", false)]
    public void OnPrecacheReloadCommand(ICommandContext context)
    {
        PluginConfig config = this.configMonitor.CurrentValue;

        if (context.IsSentByPlayer && context.Sender != null)
        {
            string requiredPermission = config.ReloadPermission;
            if (!string.IsNullOrWhiteSpace(requiredPermission) &&
                !this.core.Permission.PlayerHasPermission(context.Sender.SteamID, requiredPermission))
            {
                context.Reply(this.FormatMessage(context, "command.no_permission"));
                return;
            }
        }

        context.Reply(this.FormatMessage(context, "command.reload.start"));

        this.precacheService.Reload();
        this.cdnSyncService.TriggerSync("manual-reload");

        context.Reply(
            this.FormatMessage(context, "command.reload.success", this.precacheService.PreparedResourceCount, this.precacheService.ScannedPackageCount));
    }

    [Command("precache_status", false, "admin.precache.status", "Displays zResourcePrecacher7MC current statistics")]
    [CommandAlias("resprecache_status", false)]
    public void OnPrecacheStatusCommand(ICommandContext context)
    {
        PluginConfig config = this.configMonitor.CurrentValue;

        if (context.IsSentByPlayer && context.Sender != null)
        {
            string requiredPermission = config.StatusPermission;
            if (!string.IsNullOrWhiteSpace(requiredPermission) &&
                !this.core.Permission.PlayerHasPermission(context.Sender.SteamID, requiredPermission))
            {
                context.Reply(this.FormatMessage(context, "command.no_permission"));
                return;
            }
        }

        context.Reply(
            this.FormatMessage(context, "command.status.summary", this.precacheService.PreparedResourceCount, this.precacheService.ScannedPackageCount));

        ILocalizer localizer = this.GetContextLocalizer(context);
        string discordStatus = config.Discord.Enabled
            ? localizer["command.status.discord_enabled"]
            : localizer["command.status.discord_disabled"];

        context.Reply(
            this.FormatMessage(context, "command.status.discord", discordStatus));
    }

    [Command("precache_testwebhook", false, "admin.precache.reload", "Dispatches a test precache report to Discord webhook")]
    [CommandAlias("resprecache_testwebhook", false)]
    public void OnPrecacheTestWebhookCommand(ICommandContext context)
    {
        PluginConfig config = this.configMonitor.CurrentValue;

        if (context.IsSentByPlayer && context.Sender != null)
        {
            string requiredPermission = config.ReloadPermission;
            if (!string.IsNullOrWhiteSpace(requiredPermission) &&
                !this.core.Permission.PlayerHasPermission(context.Sender.SteamID, requiredPermission))
            {
                context.Reply(this.FormatMessage(context, "command.no_permission"));
                return;
            }
        }

        if (!config.Discord.Enabled || string.IsNullOrWhiteSpace(config.Discord.WebhookUrl))
        {
            context.Reply(this.FormatMessage(context, "command.webhook.disabled"));
            return;
        }

        context.Reply(this.FormatMessage(context, "command.webhook.sending"));

        var report = new PrecacheReport
        {
            Timestamp = DateTimeOffset.UtcNow,
            ServerHostname = this.core.ConVar.FindAsString("hostname")?.ValueAsString ?? "Counter-Strike 2 Server",
            MapName = this.precacheService.CurrentMapName,
            ElapsedMilliseconds = 1
        };

        report.VpkPackages.Add(new PrecacheVpkSummary { PackageName = "test_package.vpk", EntryCount = 2 });
        report.Items.Add(new PrecacheReportItem("characters/models/test/test_agent.vmdl", PrecacheItemStatus.Pass));
        report.Items.Add(new PrecacheReportItem("soundevents/test/test_sound.vsndevts", PrecacheItemStatus.Pass));

        _ = Task.Run(async () =>
        {
            try
            {
                await this.discordService.DispatchReportAsync(report, config.Discord);
                context.Reply(this.FormatMessage(context, "command.webhook.success"));
            }
            catch (Exception ex)
            {
                context.Reply(this.FormatMessage(context, "command.webhook.failed", ex.Message));
            }
        });
    }

    private ILocalizer GetContextLocalizer(ICommandContext context)
    {
        return context.IsSentByPlayer && context.Sender != null && context.Sender.IsValid
            ? this.core.Translation.GetPlayerLocalizer(context.Sender)
            : this.core.Localizer;
    }

    private string FormatMessage(ICommandContext context, string key, params object[] args)
    {
        ILocalizer localizer = this.GetContextLocalizer(context);
        string prefix = this.ResolvePrefix(localizer);
        string message = args.Length > 0 ? localizer[key, args] : localizer[key];
        return CombineWithPrefix(prefix, message);
    }

    private string ResolvePrefix(ILocalizer localizer)
    {
        string prefix = localizer["prefix"];
        if (!string.IsNullOrEmpty(prefix) && !string.Equals(prefix, "prefix", StringComparison.Ordinal))
        {
            return prefix;
        }

        string serverPrefix = this.core.Localizer["prefix"];
        if (!string.IsNullOrEmpty(serverPrefix) && !string.Equals(serverPrefix, "prefix", StringComparison.Ordinal))
        {
            return serverPrefix;
        }

        return string.Empty;
    }

    private static string CombineWithPrefix(string prefix, string message)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return message;
        }

        if (string.IsNullOrEmpty(message))
        {
            return prefix;
        }

        if (message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return message;
        }

        return HasTrailingSpace(prefix) || char.IsWhiteSpace(message[0])
            ? $"{prefix}{message}"
            : $"{prefix} {message}";
    }

    private static bool HasTrailingSpace(string prefix)
    {
        if (char.IsWhiteSpace(prefix[^1]))
        {
            return true;
        }

        if (prefix.EndsWith(']'))
        {
            int openIndex = prefix.LastIndexOf('[');
            if (openIndex > 0 && char.IsWhiteSpace(prefix[openIndex - 1]))
            {
                return true;
            }
        }

        return false;
    }
}
