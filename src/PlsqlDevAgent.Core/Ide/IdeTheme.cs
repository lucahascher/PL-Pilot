using System;

namespace PlsqlDevAgent.Ide
{
    /// <summary>
    /// PL/SQL Developer's own color theme setting (Configure → Preferences → User Interface → Appearance → Color theme mode).
    /// Version 17 keeps it in the registry, not in the preference files:
    /// HKCU\Software\Allround Automations\PL/SQL Developer &lt;major version&gt;\Options, values ThemeMode (Auto / Light / Dark),
    /// ThemeLightStyle and ThemeDarkStyle (the style used in each mode, e.g. "Windows 11 Dark"). Auto – the default, also when
    /// the value is missing – uses the Windows app mode. The IDE applies a change only after a restart, so the setting is read
    /// once per PL/SQL Developer process.
    /// </summary>
    public static class IdeTheme
    {
        public const string Auto = "auto", Light = "light", Dark = "dark";

        /// <summary>The setting as read from the registry; Mode is null when PL/SQL Developer has none (= Auto).</summary>
        public sealed class Setting
        {
            public string Mode;
            public string Raw;
            public string LightStyle, DarkStyle;
            public string Key;

            /// <summary>Light or dark as chosen in the IDE; null in Auto mode (then the Windows app mode decides).</summary>
            public bool? Dark => Mode == IdeTheme.Dark ? true : Mode == IdeTheme.Light ? false : (bool?)null;

            public string Describe() =>
                $"ThemeMode={(Raw ?? "(not set)")} -> {Mode ?? Auto}" +
                (string.IsNullOrEmpty(LightStyle) ? "" : $", light style '{LightStyle}'") +
                (string.IsNullOrEmpty(DarkStyle) ? "" : $", dark style '{DarkStyle}'");
        }

        /// <summary>
        /// The mode from the registry value: the index of the IDE's list (0 Auto, 1 Light, 2 Dark) or its text. Null when the
        /// value is missing or unknown (Auto).
        /// </summary>
        public static string ParseMode(object value)
        {
            switch (value)
            {
                case int i: return i == 1 ? Light : i == 2 ? Dark : i == 0 ? Auto : null;
                case long l: return ParseMode((int)Math.Max(int.MinValue, Math.Min(int.MaxValue, l)));
                case string s:
                    s = s.Trim();
                    if (int.TryParse(s, out var n)) return ParseMode(n);
                    if (s.StartsWith("dark", StringComparison.OrdinalIgnoreCase) || s.StartsWith("dunkel", StringComparison.OrdinalIgnoreCase)) return Dark;
                    if (s.StartsWith("light", StringComparison.OrdinalIgnoreCase) || s.StartsWith("hell", StringComparison.OrdinalIgnoreCase)) return Light;
                    if (s.StartsWith("auto", StringComparison.OrdinalIgnoreCase)) return Auto;
                    return null;
                default: return null;
            }
        }

        private static readonly object Sync = new object();
        private static Setting _cached;
        private static int _cachedVersion = -1;

        /// <summary>The theme setting of PL/SQL Developer <paramref name="ideVersion"/> (e.g. 1700), read once per process.</summary>
        public static Setting Read(int ideVersion)
        {
            lock (Sync)
            {
                if (_cached != null && _cachedVersion == ideVersion) return _cached;
                _cached = ReadNow(ideVersion);
                _cachedVersion = ideVersion;
                return _cached;
            }
        }

        private static Setting ReadNow(int ideVersion)
        {
            var key = @"Software\Allround Automations\PL/SQL Developer " + (ideVersion / 100) + @"\Options";
            var setting = new Setting { Key = key };
            if (ideVersion < 100) return setting;
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                {
                    if (k == null) return setting;
                    var raw = k.GetValue("ThemeMode");
                    setting.Raw = raw?.ToString();
                    setting.Mode = ParseMode(raw);
                    setting.LightStyle = k.GetValue("ThemeLightStyle") as string;
                    setting.DarkStyle = k.GetValue("ThemeDarkStyle") as string;
                }
            }
            catch (Exception ex) { Util.Log.Warn("PL/SQL Developer's theme setting could not be read: " + ex.Message); }
            return setting;
        }

        /// <summary>The Windows app mode (Settings → Personalization → Colors), which PL/SQL Developer's Auto mode follows.</summary>
        public static bool WindowsAppsUseDark()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }
    }
}
