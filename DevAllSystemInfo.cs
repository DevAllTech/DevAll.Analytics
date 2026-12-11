using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

public static class DevAllSystemInfo
{
    /// <summary>
    /// Normalized platform name, the same vocabulary the Flutter SDK sends
    /// (<c>android</c>, <c>ios</c>, <c>windows</c>, <c>macos</c>, <c>linux</c>, <c>unknown</c>), so the
    /// dashboard can group devices across SDKs. The full OS description is in <see cref="OSDescription"/>.
    /// </summary>
    public static string Platform =>
        OperatingSystem.IsAndroid() ? "android" :
        OperatingSystem.IsIOS() ? "ios" :
        OperatingSystem.IsWindows() ? "windows" :
        OperatingSystem.IsMacOS() ? "macos" :
        OperatingSystem.IsLinux() ? "linux" :
        "unknown";

    public static string OSDescription => RuntimeInformation.OSDescription;

    public static string OSVersion => Environment.OSVersion.Version.ToString();

    public static string Locale => CultureInfo.CurrentCulture.Name;

    public static bool IsPhysicalDevice => !IsRunningInContainer();

    // Exemplo simples para detectar container (pode ser aprimorado)
    private static bool IsRunningInContainer()
    {
        return Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") == "true";
    }

    public static DevAllDeviceInfo GetDefaultDeviceInfo()
    {
        return new DevAllDeviceInfo
        {
            Platform = Platform,
            OSVersion = OSVersion,
            Locale = Locale,
            IsPhysicalDevice = IsPhysicalDevice
        };
    }
}

public class DevAllDeviceInfo
{
    // camelCase on the wire to stay consistent with the Flutter/TS SDKs.
    [JsonPropertyName("platform")]
    public string Platform { get; set; } = "";

    [JsonPropertyName("osVersion")]
    public string OSVersion { get; set; } = "";

    [JsonPropertyName("locale")]
    public string Locale { get; set; } = "";

    [JsonPropertyName("isPhysicalDevice")]
    public bool IsPhysicalDevice { get; set; } = true;
}
