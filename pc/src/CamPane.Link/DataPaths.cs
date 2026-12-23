// PC 側のデータの置き場(設定・identity・台帳と、ログ)を決める。環境変数 CAMPANE_DATA_DIR があれば両方をその下に置き換える。
// DeskSlate 9965eec から写した(元は TabSpan)。番号は断りが無ければ TabSpan の仕様書の物。
namespace CamPane.Link;

public sealed record DataPaths(string DataDir, string LogDir)
{
    public const string OverrideVariable = "CAMPANE_DATA_DIR";

    public string Settings => Path.Combine(DataDir, "settings.json");

    public string Identity => Path.Combine(DataDir, "identity.bin");

    public string Devices => Path.Combine(DataDir, "devices.json");

    /// <summary>既定は %APPDATA%\CamPane と %LOCALAPPDATA%\CamPane\logs。CAMPANE_DATA_DIR があれば &lt;dir&gt; と &lt;dir&gt;\logs。</summary>
    public static DataPaths Resolve()
    {
        var dir = Environment.GetEnvironmentVariable(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            return new DataPaths(dir, Path.Combine(dir, "logs"));
        }

        return new DataPaths(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CamPane"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CamPane", "logs"));
    }
}
