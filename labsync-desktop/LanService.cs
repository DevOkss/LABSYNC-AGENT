using System;
using System.Collections.Generic;

namespace labsync_desktop
{
    public static class LanService
    {
        private static readonly object Sync = new object();
        private static LanClient _client;
        private static LanSettings _settings = new LanSettings();

        public static event Action<string> Log;
        public static event Action StatusChanged;
        public static event Action<string> FileReceived;

        public static LanSettings Settings
        {
            get
            {
                lock (Sync)
                {
                    return _settings;
                }
            }
        }

        public static bool IsClient
        {
            get
            {
                lock (Sync)
                {
                    return _client != null;
                }
            }
        }

        public static string Status
        {
            get
            {
                lock (Sync)
                {
                    return _client != null ? _client.Status : "Off";
                }
            }
        }

        public static void Start(LanSettings settings)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            settings.Normalize();
            Stop();

            lock (Sync)
            {
                _settings = settings;
                if (!settings.IsEnabled)
                {
                    return;
                }

                var client = new LanClient(settings);
                client.Log += message => Log?.Invoke(message);
                client.FileReceived += path => FileReceived?.Invoke(path);
                client.StatusChanged += status =>
                {
                    Log?.Invoke("Mother PC link " + status.ToLowerInvariant() + ".");
                    StatusChanged?.Invoke();
                };
                client.Start();
                _client = client;
            }

            Log?.Invoke("Mother PC connection: " + settings.HostAddress + ":" + settings.Port + ".");
            StatusChanged?.Invoke();
        }

        public static void Stop()
        {
            LanClient client;

            lock (Sync)
            {
                client = _client;
                _client = null;
            }

            if (client != null)
            {
                try { client.Dispose(); } catch { }
            }

            StatusChanged?.Invoke();
        }
    }
}
