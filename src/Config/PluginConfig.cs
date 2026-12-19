namespace zResourcePrecacher7MC.Config;

using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

public sealed class PluginConfig
{
    [JsonPropertyName("Log")]
    public bool Log { get; set; } = true;

    [JsonPropertyName("VerboseLog")]
    public bool VerboseLog { get; set; } = false;

    [JsonPropertyName("ScanAssetsDirectory")]
    public bool ScanAssetsDirectory { get; set; } = true;

    [JsonPropertyName("AssetsDirectory")]
    public string AssetsDirectory { get; set; } = "Assets";

    [JsonPropertyName("ReloadPermission")]
    public string ReloadPermission { get; set; } = "admin.precache.reload";

    [JsonPropertyName("StatusPermission")]
    public string StatusPermission { get; set; } = "admin.precache.status";

    [JsonPropertyName("Discord")]
    public DiscordConfig Discord { get; set; } = new();

    [JsonPropertyName("CdnSync")]
    public CdnSyncConfig CdnSync { get; set; } = new();

    [JsonPropertyName("Resources")]
    public HashSet<string> Resources { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("Version")]
    public int Version { get; set; } = 1;
}

public sealed class DiscordConfig
{
    [JsonPropertyName("Enabled")]
    public bool Enabled { get; set; } = false;

    [JsonPropertyName("WebhookUrl")]
    public string WebhookUrl { get; set; } = string.Empty;

    [JsonPropertyName("BotName")]
    public string BotName { get; set; } = "zResourcePrecacher7MC";

    [JsonPropertyName("AvatarUrl")]
    public string AvatarUrl { get; set; } = string.Empty;

    [JsonPropertyName("SendEmbed")]
    public bool SendEmbed { get; set; } = true;

    [JsonPropertyName("AttachLogFile")]
    public bool AttachLogFile { get; set; } = true;

    [JsonPropertyName("EmbedColorHex")]
    public string EmbedColorHex { get; set; } = "#2ECC71";

    [JsonPropertyName("SaveLocalLogFile")]
    public bool SaveLocalLogFile { get; set; } = true;

    [JsonPropertyName("LocalLogDirectory")]
    public string LocalLogDirectory { get; set; } = "logs/precache";
}

public sealed class CdnSyncConfig
{
    [JsonPropertyName("Enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("MetaUrl")]
    public string MetaUrl { get; set; } = "https://cdn.vhming.com/uploader/precache/meta.jsonc";

    [JsonPropertyName("DeleteRemovedPackages")]
    public bool DeleteRemovedPackages { get; set; } = false;

    [JsonPropertyName("RequestTimeoutSeconds")]
    public int RequestTimeoutSeconds { get; set; } = 60;

    [JsonPropertyName("StateFileName")]
    public string StateFileName { get; set; } = "cdn_state.json";
}
