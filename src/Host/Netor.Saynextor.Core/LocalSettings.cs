using System.Text.Json;
using System.Text.Json.Serialization;

namespace Netor.Saynextor.Core;

public sealed record VoiceOptions(int Version, string? Model, string? WelcomeText, string? Instructions, string? VoiceId = null, string? ApiKey = null)
{
    public string? VoiceName { get; init; }
    public Dictionary<string,string>? Fields { get; init; }
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra { get; set; }
    [JsonIgnore] public string DisplayVoice => string.IsNullOrEmpty(VoiceId) ? "供应商默认" :
        string.IsNullOrWhiteSpace(VoiceName) || VoiceName == VoiceId ? "已保存音色（离线待确认）" : VoiceName;
    public override string ToString() => $"VoiceOptions(Version={Version}, Model={Model})";
}

public sealed record SharedVoice(string? WelcomeText, string? Instructions);

public sealed class Preferences
{
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra { get; set; }
    public SharedVoice? Common { get; set; }
    public SharedVoice Resolve(VoiceOptions? legacy) => new(Common?.WelcomeText ?? legacy?.WelcomeText,
        VoiceDefaults.Unset(Common?.Instructions ?? legacy?.Instructions)
            ? VoiceDefaults.Instructions : Common?.Instructions ?? legacy?.Instructions);
    public Dictionary<string, VoiceOptions> Voice { get; set; } = new();
    public bool Standby { get; set; }
    public string WakeWord { get; set; } = "小薇";
    public string[] WakeWords { get; set; } = [];
    public bool WakeConsent { get; set; }
    public bool PauseMotion { get; set; }
    public string? ProviderId { get; set; }
    // 默认动画（首次启动或旧配置未写 animationId 时）：小眸 Blink 的一对眼睛插件。
    // 显式保存为 null 表示改回内置“玻璃原子”，不会被这里覆盖。
    public string? AnimationId { get; set; } = "blink";
    public HashSet<string> EnabledTools { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Preferences))]
internal partial class SettingsJson : JsonSerializerContext { }

public sealed class LocalSettings
{
    // 首次启动默认开启待机监听（Standby + WakeConsent），已有设置文件时仍按保存值。
    public Preferences Value { get; } = new() { WakeWords = ["小薇"], Standby = true, WakeConsent = true };
    public string? Warning { get; private set; }
    public string? DirectoryPath { get; }
    private readonly string? _file;

    public LocalSettings() : this(AppContext.BaseDirectory) { }

    public LocalSettings(string baseDirectory)
    {
        try
        {
            if (!Path.IsPathFullyQualified(baseDirectory)) throw new IOException();
            DirectoryPath = Path.Combine(baseDirectory, "settings");
            Directory.CreateDirectory(DirectoryPath);
            var file = Path.Combine(DirectoryPath, "settings.json");
            try
            {
                using var input = File.OpenRead(file);
                var data = JsonSerializer.Deserialize(input, SettingsJson.Default.Preferences);
                if (data?.EnabledTools is null || data.Voice is null ||
                    !Valid(data.ProviderId) || !Valid(data.AnimationId) || data.EnabledTools.Any(id => id is null || !Valid(id)))
                    throw new JsonException();
                bool legacy = data.WakeWords is not { Length: > 0 } || !data.WakeConsent;
                if (data.WakeWords is not { Length: > 0 })
                    data.WakeWords = [string.IsNullOrWhiteSpace(data.WakeWord) ? "小薇" : data.WakeWord];
                if (legacy || data.WakeWords.Any(string.IsNullOrWhiteSpace))
                {
                    if (data.Standby) Warning = "已暂停旧版待机偏好，请在设置中重新开启";
                    data.Standby = data.WakeConsent = false;
                }
                data.WakeWord = data.WakeWords[0];
                Value = data;
            }
            catch (FileNotFoundException) { /* First launch. */ }
            _file = file;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Warning = "启动目录 settings/settings.json 不可用 · 仅本次有效，未覆盖原文件";
        }
    }

    private static bool Valid(string? id) => id is null || (id.Length > 0 && id != "host" &&
        char.IsAsciiLetterLower(id[0]) && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'));

    private static FileStreamOptions CreateOptions()
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return options;
    }

    public void Save()
    {
        if (_file is null) return;
        var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temp, CreateOptions()))
            {
                JsonSerializer.Serialize(output, Value, SettingsJson.Default.Preferences);
                output.Flush(true);
            }
            File.Move(temp, _file, overwrite: true);
            Warning = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warning = "启动目录 settings/settings.json 保存失败 · 更改仅本次有效";
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }
}
