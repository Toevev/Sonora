namespace Sonora.Models;

/// <summary>可选的录音设备。</summary>
public sealed class AudioDeviceInfo
{
    public AudioDeviceInfo(string id, string friendlyName, bool isSystemDefault = false)
    {
        Id = id ?? string.Empty;
        FriendlyName = string.IsNullOrWhiteSpace(friendlyName) ? "未命名麦克风" : friendlyName.Trim();
        IsSystemDefault = isSystemDefault;
    }

    /// <summary>「系统默认麦克风」这一虚拟项，Id 为空，启动时由 WASAPI 解析默认设备。</summary>
    public static AudioDeviceInfo SystemDefault { get; } = new(string.Empty, "系统默认麦克风", true);

    public string Id { get; }

    public string FriendlyName { get; }

    public bool IsSystemDefault { get; }

    public string DisplayName => IsSystemDefault ? "系统默认麦克风（自动）" : FriendlyName;

    public override string ToString() => DisplayName;
}
