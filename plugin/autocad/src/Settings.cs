using System;
using System.IO;
using System.Text.Json;

namespace BimCheck.AutoCad
{
    /// <summary>User settings, stored in %APPDATA%\BimCheck\settings.json. Every value has a working default.</summary>
    internal sealed class Settings
    {
        /// <summary>Re-check the drawing every time it is saved (while the BIMCheck panel is open).</summary>
        public bool AutoCheckOnSave { get; set; } = true;

        /// <summary>Use an engine that is already running (for development), e.g. http://127.0.0.1:8765. Normally empty: the plugin starts its own.</summary>
        public string? EngineUrl { get; set; }

        /// <summary>python.exe to use when the bundled runtime is missing.</summary>
        public string? PythonPath { get; set; }

        private static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BimCheck");
        private static readonly string FilePath = Path.Combine(Dir, "settings.json");
        private static Settings? _current;

        public static Settings Current => _current ??= Load();

        public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BimCheck", "data");

        private static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
            }
            catch { /* corrupt file: fall back to defaults */ }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { /* settings are a convenience, never fatal */ }
        }
    }
}
