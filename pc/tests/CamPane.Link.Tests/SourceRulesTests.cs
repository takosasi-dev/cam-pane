// ソースと参照の決まり(CamPane の番号): HTTP のクライアントが無い(AC-9・INV-7)、音の API が無い(AC-8・INV-2)、App が asInvoker(AC-9・INV-1)、
// 仮想カメラ・ドライバの登録が無い(INV-1)、CamPane.Link が CamPane.Platform を参照しない。DeskSlate 9965eec の同じ名前のテストを書き直した。
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace CamPane.Link.Tests;

public sealed partial class SourceRulesTests
{
    [GeneratedRegex(@"\b(HttpClient|WebClient|HttpWebRequest|ClientWebSocket|WebRequest)\b")]
    private static partial Regex NetClients();

    // 音の入出力(WASAPI・waveIn/Out・DirectSound・MediaPlayer・SoundPlayer・SystemSounds・Beep・PlaySound・XAudio2・MF の音の種類)
    [GeneratedRegex(@"\b(NAudio|IAudioClient|IMMDevice|waveIn\w*|waveOut\w*|DirectSound\w*|MediaPlayer|SoundPlayer|SystemSounds|Console\.Beep|PlaySound|XAudio2|MFMediaType_Audio|MFAudioFormat\w*)\b")]
    private static partial Regex AudioApis();

    // 仮想カメラ(MFCreateVirtualCamera)・ドライバの導入
    [GeneratedRegex(@"\b(MFCreateVirtualCamera|IMFVirtualCamera|DiInstallDriver|SetupCopyOEMInf|UpdateDriverForPlugAndPlayDevices)\b")]
    private static partial Regex DriverApis();

    private static string PcDir([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static bool Under(string file, string folder) =>
        file.Contains($"{Path.DirectorySeparatorChar}{folder}{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static List<string> Sources(string sub) =>
        [.. Directory.EnumerateFiles(Path.Combine(PcDir(), sub), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".txt", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
            .Where(f => !Under(f, "obj") && !Under(f, "bin"))];

    [Fact]
    public void AC9_HTTP_のクライアントは_PC_側のどこにも無い()
    {
        var files = Sources("src");
        Assert.NotEmpty(files);
        Assert.DoesNotContain(files, f => NetClients().IsMatch(File.ReadAllText(f)));
    }

    [Fact]
    public void AC8_音の入力と出力の_API_と_仮想カメラ_ドライバは_PC_側のどこにも無い()
    {
        var files = Sources("src").Concat(Sources("tests")).Where(f => !f.EndsWith(nameof(SourceRulesTests) + ".cs", StringComparison.Ordinal)).ToList();
        Assert.Contains(files, f => f.EndsWith("NativeMethods.txt", StringComparison.Ordinal));
        Assert.DoesNotContain(files, f => AudioApis().IsMatch(File.ReadAllText(f)));
        Assert.DoesNotContain(files, f => DriverApis().IsMatch(File.ReadAllText(f)));
    }

    [Fact]
    public void AC9_App_のマニフェストは_asInvoker()
    {
        var manifest = File.ReadAllText(Path.Combine(PcDir(), "src", "CamPane.App", "app.manifest"));
        Assert.Contains("""<requestedExecutionLevel level="asInvoker" uiAccess="false" />""", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("requireAdministrator", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("highestAvailable", manifest, StringComparison.Ordinal);
        Assert.Contains("<ApplicationManifest>app.manifest</ApplicationManifest>",
            File.ReadAllText(Path.Combine(PcDir(), "src", "CamPane.App", "CamPane.App.csproj")), StringComparison.Ordinal);
    }

    [Fact]
    public void CamPane_Link_は_CamPane_Platform_を参照しない()
    {
        Assert.DoesNotContain(typeof(LinkServer).Assembly.GetReferencedAssemblies(), a => a.Name == "CamPane.Platform");
        Assert.DoesNotContain("CamPane.Platform.csproj", File.ReadAllText(Path.Combine(PcDir(), "src", "CamPane.Link", "CamPane.Link.csproj")), StringComparison.Ordinal);
    }
}
