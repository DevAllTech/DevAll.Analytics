namespace DevAll.Analytics
{
    /// <summary>
    /// Manages a stable per-installation device identifier (UUID), persisted
    /// locally so events can be traced back to a specific installation.
    /// </summary>
    public static class DevAllDeviceIdentity
    {
        private static readonly object _lock = new();
        private static string? _cached;

        /// <summary>
        /// Returns the persisted device id, creating and storing a new UUID on the
        /// first call. Falls back to an in-memory id if local persistence fails.
        /// </summary>
        public static string GetOrCreateDeviceId()
        {
            if (_cached != null) return _cached;

            lock (_lock)
            {
                if (_cached != null) return _cached;

                try
                {
                    var file = GetStoragePath();

                    if (File.Exists(file))
                    {
                        var existing = File.ReadAllText(file).Trim();
                        if (Guid.TryParse(existing, out _))
                        {
                            _cached = existing;
                            return _cached;
                        }
                    }

                    var id = Guid.NewGuid().ToString();
                    var dir = Path.GetDirectoryName(file);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(file, id);
                    _cached = id;
                    return _cached;
                }
                catch
                {
                    // Persistence unavailable (permissions, sandbox): keep a stable
                    // id for the lifetime of the process at least.
                    _cached = Guid.NewGuid().ToString();
                    return _cached;
                }
            }
        }

        private static string GetStoragePath()
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(baseDir)) baseDir = Path.GetTempPath();
            return Path.Combine(baseDir, "DevAllAnalytics", "device_id");
        }
    }
}
