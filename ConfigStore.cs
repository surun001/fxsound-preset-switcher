using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace FxSoundDevicePresetSwitcher
{
    public class DeviceBinding
    {
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string PresetName { get; set; }

        public DeviceBinding()
        {
            DeviceId = string.Empty;
            DeviceName = string.Empty;
            PresetName = string.Empty;
        }
    }

    public class BindingConfig
    {
        public List<DeviceBinding> Bindings { get; set; }
        public bool Paused { get; set; }
        public List<string> KnownPresetOrder { get; set; }

        public BindingConfig()
        {
            Bindings = new List<DeviceBinding>();
            Paused = false;
            KnownPresetOrder = new List<string>();
        }
    }

    public static class ConfigStore
    {
        public const string ConfigFileName = "DevicePresetBindings.json";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "FxSoundDevicePresetSwitcher";

        public static string ResolveConfigPath(string fxSoundDir, string exeDir)
        {
            if (!string.IsNullOrEmpty(fxSoundDir))
            {
                string dataDir = Path.Combine(fxSoundDir, "Data");
                if (Directory.Exists(dataDir))
                {
                    return Path.Combine(dataDir, ConfigFileName);
                }
            }
            return Path.Combine(exeDir, ConfigFileName);
        }

        public static BindingConfig Load(string configPath)
        {
            BindingConfig cfg = new BindingConfig();
            if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath))
            {
                return cfg;
            }

            try
            {
                string json = File.ReadAllText(configPath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return cfg;
                }

                JavaScriptSerializer serializer = new JavaScriptSerializer();
                BindingConfig loaded = serializer.Deserialize<BindingConfig>(json);
                if (loaded != null)
                {
                    if (loaded.Bindings == null) loaded.Bindings = new List<DeviceBinding>();
                    if (loaded.KnownPresetOrder == null) loaded.KnownPresetOrder = new List<string>();
                    // Normalize nulls
                    List<DeviceBinding> clean = new List<DeviceBinding>();
                    foreach (DeviceBinding b in loaded.Bindings)
                    {
                        if (b == null) continue;
                        string id = (b.DeviceId ?? string.Empty).Trim();
                        string name = (b.DeviceName ?? string.Empty).Trim();
                        string preset = (b.PresetName ?? string.Empty).Trim();
                        if (string.IsNullOrEmpty(id) && string.IsNullOrEmpty(name)) continue;
                        if (string.IsNullOrEmpty(preset)) continue;
                        DeviceBinding nb = new DeviceBinding();
                        nb.DeviceId = id;
                        nb.DeviceName = name;
                        nb.PresetName = preset;
                        clean.Add(nb);
                    }
                    loaded.Bindings = clean;
                    cfg = loaded;
                }
            }
            catch
            {
                // Return default empty config if file is corrupted
            }

            return cfg;
        }

        public static void Save(string configPath, BindingConfig config)
        {
            if (string.IsNullOrEmpty(configPath))
                throw new ArgumentException("configPath is empty");
            if (config == null)
                config = new BindingConfig();
            if (config.Bindings == null) config.Bindings = new List<DeviceBinding>();
            if (config.KnownPresetOrder == null) config.KnownPresetOrder = new List<string>();

            string dir = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            string rawJson = serializer.Serialize(config);
            string formatted = PrettyFormatJson(UnescapeUnicode(rawJson));

            string tempPath = configPath + ".tmp";
            File.WriteAllText(tempPath, formatted, new UTF8Encoding(false));
            if (File.Exists(configPath))
            {
                File.Replace(tempPath, configPath, null);
            }
            else
            {
                File.Move(tempPath, configPath);
            }
        }

        public static DeviceBinding FindBinding(BindingConfig config, string deviceId, string deviceName)
        {
            if (config == null || config.Bindings == null) return null;

            string id = (deviceId ?? string.Empty).Trim();
            string name = (deviceName ?? string.Empty).Trim();

            if (!string.IsNullOrEmpty(id))
            {
                for (int i = 0; i < config.Bindings.Count; i++)
                {
                    DeviceBinding b = config.Bindings[i];
                    if (b != null && !string.IsNullOrEmpty(b.DeviceId) &&
                        string.Equals(b.DeviceId, id, StringComparison.OrdinalIgnoreCase))
                    {
                        return b;
                    }
                }
            }

            if (!string.IsNullOrEmpty(name))
            {
                for (int i = 0; i < config.Bindings.Count; i++)
                {
                    DeviceBinding b = config.Bindings[i];
                    if (b != null && !string.IsNullOrEmpty(b.DeviceName) &&
                        string.Equals(b.DeviceName, name, StringComparison.Ordinal))
                    {
                        return b;
                    }
                }
            }

            return null;
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetAutoStart(bool enabled, string exePath)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null)
                {
                    throw new InvalidOperationException("无法打开当前用户的启动项注册表键。");
                }

                if (enabled)
                {
                    string cmd = "\"" + exePath + "\" --minimized";
                    key.SetValue(RunValueName, cmd, RegistryValueKind.String);
                }
                else
                {
                    if (key.GetValue(RunValueName) != null)
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
        }

        private static string UnescapeUnicode(string json)
        {
            // Convert \uXXXX (except control characters < 0x20) to literal UTF-8 chars for readability
            return Regex.Replace(json, @"\\u([0-9a-fA-F]{4})", delegate(Match m)
            {
                int code = Convert.ToInt32(m.Groups[1].Value, 16);
                if (code < 0x20 || code == 0x22 || code == 0x5C || code == 0x7F)
                {
                    return m.Value;
                }
                return ((char)code).ToString();
            });
        }

        private static string PrettyFormatJson(string json)
        {
            StringBuilder sb = new StringBuilder(json.Length + 128);
            bool inString = false;
            bool escaped = false;
            int indent = 0;

            for (int i = 0; i < json.Length; i++)
            {
                char ch = json[i];

                if (escaped)
                {
                    sb.Append(ch);
                    escaped = false;
                    continue;
                }

                if (ch == '\\' && inString)
                {
                    sb.Append(ch);
                    escaped = true;
                    continue;
                }

                if (ch == '"')
                {
                    inString = !inString;
                    sb.Append(ch);
                    continue;
                }

                if (inString)
                {
                    sb.Append(ch);
                    continue;
                }

                switch (ch)
                {
                    case '{':
                    case '[':
                        sb.Append(ch);
                        // Look ahead for empty object/array
                        int next = i + 1;
                        while (next < json.Length && char.IsWhiteSpace(json[next])) next++;
                        if (next < json.Length && ((ch == '{' && json[next] == '}') || (ch == '[' && json[next] == ']')))
                        {
                            sb.Append(json[next]);
                            i = next;
                        }
                        else
                        {
                            indent++;
                            sb.AppendLine();
                            AppendIndent(sb, indent);
                        }
                        break;
                    case '}':
                    case ']':
                        indent--;
                        if (indent < 0) indent = 0;
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        sb.Append(ch);
                        break;
                    case ',':
                        sb.Append(ch);
                        sb.AppendLine();
                        AppendIndent(sb, indent);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    default:
                        if (!char.IsWhiteSpace(ch))
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }

            sb.AppendLine();
            return sb.ToString();
        }

        private static void AppendIndent(StringBuilder sb, int level)
        {
            for (int i = 0; i < level; i++)
            {
                sb.Append("  ");
            }
        }
    }
}
