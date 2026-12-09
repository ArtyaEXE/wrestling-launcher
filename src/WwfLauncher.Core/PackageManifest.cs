using System.Text.Json;
using System.Text.Json.Serialization;

namespace WwfLauncher.Core;

public sealed class PackageFile
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

/// <summary>Метаданные версии (план §4.2). Опубликованный объект неизменяем.</summary>
public sealed class PackageManifest
{
    public int Schema { get; set; } = 1;
    public string Product { get; set; } = "WWF-WrestleMania";
    public string Channel { get; set; } = "";
    public int Version { get; set; }
    public string BuildId { get; set; } = "";
    public string Commit { get; set; } = "";
    /// <summary>Откуда взята ревизия: сведения о сборке, аргумент публикации или HEAD рабочего дерева.</summary>
    public string CommitSource { get; set; } = "";
    /// <summary>Время сборки игры из build-info.txt; пусто, если сведений о сборке не было.</summary>
    public string BuiltUtc { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; }
    public string Exe { get; set; } = "wwf_game.exe";
    public string Notes { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public List<PackageFile> Files { get; set; } = new();
    /// <summary>Пути внутри payload, которые копируются в профиль при первой установке.</summary>
    public List<string> Seed { get; set; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);

    public static PackageManifest Deserialize(string json) =>
        JsonSerializer.Deserialize<PackageManifest>(json, JsonOptions)
        ?? throw new InvalidDataException("Пустой манифест версии.");

    public long TotalBytes => Files.Sum(f => f.Size);
}

public static class Channels
{
    public const string Stable = "stable";
    public const string Test = "test";

    public static string Display(string channel) => channel switch
    {
        Stable => "Stable",
        Test => "Test",
        _ => channel,
    };
}

public static class ChannelNames
{
    public static bool IsKnown(string channel) => channel is Channels.Stable or Channels.Test;
}
