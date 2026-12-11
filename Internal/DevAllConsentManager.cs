namespace DevAll.Analytics;

/// <summary>
/// User consent (GDPR/LGPD). When revoked, every event is dropped. Persisted in a small file so it
/// survives restarts. Opt-out model like the Flutter SDK: with no decision recorded, tracking is on.
/// </summary>
internal sealed class DevAllConsentManager
{
    public const string FileName = "consent";

    private readonly string _file;
    private readonly Action<string> _log;
    private readonly object _lock = new();
    private bool? _granted;

    public DevAllConsentManager(string directory, Action<string> log)
    {
        _file = Path.Combine(directory, FileName);
        _log = log;
        _granted = Load();
    }

    /// <summary>The recorded decision, or null when the user has not decided yet.</summary>
    public bool? IsConsentGranted
    {
        get { lock (_lock) return _granted; }
    }

    public bool IsTrackingAllowed
    {
        get { lock (_lock) return _granted ?? true; }
    }

    public void SetConsent(bool granted)
    {
        lock (_lock)
        {
            _granted = granted;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.WriteAllText(_file, granted ? "true" : "false");
            }
            catch (Exception ex)
            {
                _log($"Failed to persist consent: {ex.Message}");
            }
        }

        _log($"Consent {(granted ? "granted" : "revoked")}.");
    }

    private bool? Load()
    {
        try
        {
            if (!File.Exists(_file)) return null;
            return bool.TryParse(File.ReadAllText(_file).Trim(), out var value) ? value : null;
        }
        catch
        {
            return null;
        }
    }
}
