// PC 側の設定(仕様書 §9.3)と、その読み書き(TabSpan の FR-26)。範囲の外の値・null は既定に直す。
// 読めない(壊れた JSON、知らない schemaVersion)ときは既定値にし、元のファイルを settings.broken-<yyyyMMdd-HHmmss>.json に残す。
// 書くときは、同じフォルダの一時ファイルに書いてから置き換える。
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace CamPane.Core;

/// <summary>映像のウィンドウの位置・大きさ(DIP)と、FR-6 の選んだ状態。rotation は 0・90・180・270。</summary>
public sealed record WindowSettings
{
    public const double MinSize = 160;
    public const double MaxSize = 16384;

    public double X { get; init; } = 100;
    public double Y { get; init; } = 100;
    public double Width { get; init; } = 640;
    public double Height { get; init; } = 360;
    public bool Topmost { get; init; }
    public bool Mirror { get; init; }
    public int Rotation { get; init; }
    public bool Borderless { get; init; }

    public WindowSettings Normalize() => this with
    {
        X = double.IsFinite(X) ? X : 100,
        Y = double.IsFinite(Y) ? Y : 100,
        Width = Width is >= MinSize and <= MaxSize ? Width : 640,
        Height = Height is >= MinSize and <= MaxSize ? Height : 360,
        Rotation = Rotation is 0 or 90 or 180 or 270 ? Rotation : 0,
    };
}

public sealed record Settings
{
    public const int CurrentSchema = 1;
    public const int DefaultPort = 47817;

    public int SchemaVersion { get; init; } = CurrentSchema;
    public int Port { get; init; } = DefaultPort;
    public bool UsbEnabled { get; init; } = true;
    public bool LanEnabled { get; init; }
    public string AdbPath { get; init; } = "";
    public WindowSettings Window { get; init; } = new();
    public bool KeepWindowOnDisconnect { get; init; }
    public string SnapshotDir { get; init; } = "";
    public bool StartWithWindows { get; init; }
    public string Language { get; init; } = "auto";

    /// <summary>範囲の外の値を既定に直す。JSON の null も既定に直す。</summary>
    public Settings Normalize() => this with
    {
        Port = Port is >= 1024 and <= 65535 ? Port : DefaultPort,
        AdbPath = AdbPath ?? "",
        Window = (Window ?? new WindowSettings()).Normalize(),
        SnapshotDir = SnapshotDir ?? "",
        Language = Language is "auto" or "ja" or "en" ? Language : "auto",
    };
}

public sealed class SettingsStore(string path, IClock clock)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), // 保存先のフォルダの日本語を \u にしない
    };

    /// <summary>設定を読む。壊れていたら、既定値と、残した元のファイルの場所を返す(呼ぶ側がログに書く)。</summary>
    public (Settings Settings, string? BrokenCopy) Load()
    {
        if (!File.Exists(path))
        {
            return (new Settings(), null);
        }

        Settings? loaded;
        try
        {
            loaded = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(path), Options);
        }
        catch (JsonException)
        {
            loaded = null;
        }

        if (loaded is null || loaded.SchemaVersion != Settings.CurrentSchema)
        {
            var broken = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $"settings.broken-{clock.UtcNow.ToLocalTime():yyyyMMdd-HHmmss}.json");
            File.Move(path, broken, overwrite: true);
            return (new Settings(), broken);
        }

        return (loaded.Normalize(), null);
    }

    public void Save(Settings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, Serialize(settings));
        File.Move(temp, path, overwrite: true);
    }

    public static string Serialize(Settings settings) => JsonSerializer.Serialize(settings, Options);
}
