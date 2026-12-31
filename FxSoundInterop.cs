using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Xml;

namespace FxSoundDevicePresetSwitcher
{
    public class FxSoundState
    {
        public string OutputDeviceId { get; set; }
        public string OutputDeviceName { get; set; }
        public string Preset { get; set; }
        public bool PowerOn { get; set; }
        public bool FromLiveUi { get; set; }
        public string SettingsPath { get; set; }
        public DateTime LastWriteUtc { get; set; }

        public FxSoundState()
        {
            OutputDeviceId = string.Empty;
            OutputDeviceName = string.Empty;
            Preset = string.Empty;
            PowerOn = false;
            FromLiveUi = false;
            SettingsPath = string.Empty;
            LastWriteUtc = DateTime.MinValue;
        }

        public string DeviceKey
        {
            get
            {
                if (!string.IsNullOrEmpty(OutputDeviceId)) return OutputDeviceId.Trim();
                return (OutputDeviceName ?? string.Empty).Trim();
            }
        }
    }

    public class PlaybackDeviceInfo
    {
        public string DeviceId { get; set; }
        public string FriendlyName { get; set; }

        public PlaybackDeviceInfo(string deviceId, string friendlyName)
        {
            DeviceId = deviceId ?? string.Empty;
            FriendlyName = friendlyName ?? string.Empty;
        }
    }

    public enum PresetSwitchStatus
    {
        AlreadyMatched,
        Switched,
        PowerOffDeferred,
        StalledOrNotReady,
        TargetNotFound,
        Cancelled,
        NoWindow,
        SettingsUnavailable
    }

    public class PresetSwitchResult
    {
        public PresetSwitchStatus Status { get; set; }
        public int Steps { get; set; }
        public string FinalPreset { get; set; }
        public string Message { get; set; }

        public PresetSwitchResult(PresetSwitchStatus status, int steps, string finalPreset, string message)
        {
            Status = status;
            Steps = steps;
            FinalPreset = finalPreset ?? string.Empty;
            Message = message ?? string.Empty;
        }
    }

    public static class FxSoundInterop
    {
        public const string HotkeyWindowTitle = "FxSoundLLHotkeys";
        public const uint WM_HOTKEY = 0x0312;
        public const int HotkeyNextPreset = 1003;     // 0x3EB
        public const int HotkeyPreviousPreset = 1004; // 0x3EC
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        #region Win32 P/Invoke

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeoutW(
            IntPtr hWnd,
            uint msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        #endregion

        #region WASAPI COM Interop

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumeratorComObject
        {
        }

        private enum EDataFlow
        {
            eRender = 0,
            eCapture = 1,
            eAll = 2
        }

        private const uint DEVICE_STATE_ACTIVE = 0x00000001;
        private const uint STGM_READ = 0x00000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;

            public PROPERTYKEY(Guid guid, uint id)
            {
                fmtid = guid;
                pid = id;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public IntPtr p;
            public IntPtr p2;
        }

        private const ushort VT_LPWSTR = 31;

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(EDataFlow dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(EDataFlow dataFlow, int role, out IMMDevice ppEndpoint);

            [PreserveSig]
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

            [PreserveSig]
            int RegisterEndpointNotificationCallback(IntPtr pClient);

            [PreserveSig]
            int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);

            [PreserveSig]
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

            [PreserveSig]
            int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);

            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

            [PreserveSig]
            int GetState(out uint pdwState);
        }

        [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            [PreserveSig]
            int GetCount(out uint cProps);

            [PreserveSig]
            int GetAt(uint iProp, out PROPERTYKEY pkey);

            [PreserveSig]
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);

            [PreserveSig]
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);

            [PreserveSig]
            int Commit();
        }

        private static readonly PROPERTYKEY PKEY_Device_FriendlyName =
            new PROPERTYKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

        #endregion

        public static bool IsFxSoundDirectory(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;

            if (File.Exists(Path.Combine(dir, @"Data\FxSoundLL.settings"))) return true;
            if (File.Exists(Path.Combine(dir, "FxSound 电竞定制版.exe"))) return true;
            if (File.Exists(Path.Combine(dir, "FxSoundLL.exe"))) return true;
            if (Directory.Exists(Path.Combine(dir, "Factsoft"))) return true;
            return false;
        }

        public static string GetProcessDirectory(uint pid)
        {
            if (pid == 0) return string.Empty;
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return string.Empty;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint size = (uint)sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref size))
                {
                    string exePath = sb.ToString();
                    return Path.GetDirectoryName(exePath) ?? string.Empty;
                }
            }
            finally
            {
                CloseHandle(hProc);
            }
            return string.Empty;
        }

        private class WindowCandidate
        {
            public IntPtr Hwnd;
            public uint Pid;
            public string Dir;
        }

        public static IntPtr FindHotkeyWindow(string preferredDir, out uint foundPid, out string foundDir)
        {
            foundPid = 0;
            foundDir = string.Empty;
            List<WindowCandidate> candidates = new List<WindowCandidate>();

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                int len = GetWindowTextLengthW(hWnd);
                if (len == HotkeyWindowTitle.Length)
                {
                    StringBuilder sb = new StringBuilder(len + 2);
                    GetWindowTextW(hWnd, sb, sb.Capacity);
                    if (string.Equals(sb.ToString(), HotkeyWindowTitle, StringComparison.Ordinal))
                    {
                        uint pid;
                        GetWindowThreadProcessId(hWnd, out pid);
                        string dir = GetProcessDirectory(pid);
                        WindowCandidate wc = new WindowCandidate();
                        wc.Hwnd = hWnd;
                        wc.Pid = pid;
                        wc.Dir = dir;
                        candidates.Add(wc);
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (candidates.Count == 0) return IntPtr.Zero;

            if (!string.IsNullOrEmpty(preferredDir))
            {
                string normPref = NormalizeDir(preferredDir);
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (!string.IsNullOrEmpty(candidates[i].Dir) &&
                        string.Equals(NormalizeDir(candidates[i].Dir), normPref, StringComparison.OrdinalIgnoreCase))
                    {
                        foundPid = candidates[i].Pid;
                        foundDir = candidates[i].Dir;
                        return candidates[i].Hwnd;
                    }
                }
            }

            foundPid = candidates[0].Pid;
            foundDir = candidates[0].Dir;
            return candidates[0].Hwnd;
        }

        public static IntPtr FindMainWindow(uint fxPid)
        {
            if (fxPid == 0) return IntPtr.Zero;

            IntPtr exactMatch = IntPtr.Zero;
            IntPtr fallbackMatch = IntPtr.Zero;

            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid != fxPid) return true;

                StringBuilder clsSb = new StringBuilder(128);
                GetClassNameW(hWnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (!cls.StartsWith("JUCE_", StringComparison.Ordinal)) return true;

                int len = GetWindowTextLengthW(hWnd);
                if (len <= 0) return true;

                StringBuilder titleSb = new StringBuilder(len + 2);
                GetWindowTextW(hWnd, titleSb, titleSb.Capacity);
                string title = titleSb.ToString();

                if (title.IndexOf("FxSound", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    exactMatch = hWnd;
                    return false;
                }

                if (fallbackMatch == IntPtr.Zero)
                {
                    fallbackMatch = hWnd;
                }
                return true;
            }, IntPtr.Zero);

            return exactMatch != IntPtr.Zero ? exactMatch : fallbackMatch;
        }

        public static string NormalizePresetName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            return name.Trim().TrimEnd('*').Trim();
        }

        public static bool PresetNamesMatch(string actual, string target)
        {
            string a = (actual ?? string.Empty).Trim();
            string t = (target ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(t)) return false;
            if (string.Equals(a, t, StringComparison.Ordinal)) return true;
            return string.Equals(NormalizePresetName(a), NormalizePresetName(t), StringComparison.Ordinal);
        }

        public static FxSoundState ReadCombinedState(
            FxSoundUiSession uiSession,
            IntPtr mainHwnd,
            string settingsPath,
            List<PlaybackDeviceInfo> playbackDevices)
        {
            FxSoundState diskState = ReadSettings(settingsPath);

            string uiPreset = string.Empty;
            string uiDeviceName = string.Empty;
            bool uiPresetEnabled = false;
            bool uiOk = false;

            if (uiSession != null && mainHwnd != IntPtr.Zero)
            {
                uiOk = uiSession.TryRead(mainHwnd, out uiPreset, out uiDeviceName, out uiPresetEnabled);
            }

            if (uiOk)
            {
                FxSoundState live = new FxSoundState();
                live.FromLiveUi = true;
                live.Preset = uiPreset;
                live.OutputDeviceName = uiDeviceName;
                live.PowerOn = uiPresetEnabled;
                live.SettingsPath = settingsPath ?? string.Empty;
                live.LastWriteUtc = diskState != null ? diskState.LastWriteUtc : DateTime.MinValue;

                // Resolve DeviceId from live device list first
                string resolvedId = ResolveDeviceIdByName(uiDeviceName, playbackDevices);
                if (string.IsNullOrEmpty(resolvedId) && diskState != null &&
                    string.Equals((diskState.OutputDeviceName ?? string.Empty).Trim(), (uiDeviceName ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    resolvedId = diskState.OutputDeviceId;
                }
                live.OutputDeviceId = resolvedId;
                return live;
            }

            if (diskState != null)
            {
                diskState.FromLiveUi = false;
            }
            return diskState;
        }

        private static string ResolveDeviceIdByName(string deviceName, List<PlaybackDeviceInfo> devices)
        {
            string target = (deviceName ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(target) || devices == null || devices.Count == 0) return string.Empty;

            for (int i = 0; i < devices.Count; i++)
            {
                if (string.Equals((devices[i].FriendlyName ?? string.Empty).Trim(), target, StringComparison.Ordinal))
                {
                    return devices[i].DeviceId;
                }
            }
            for (int i = 0; i < devices.Count; i++)
            {
                if (string.Equals((devices[i].FriendlyName ?? string.Empty).Trim(), target, StringComparison.OrdinalIgnoreCase))
                {
                    return devices[i].DeviceId;
                }
            }
            return string.Empty;
        }

        public static string ResolveFxSoundDirectory(string exeBaseDir, out IntPtr hotkeyHwnd, out uint pid)
        {
            string baseDir = NormalizeDir(exeBaseDir);
            bool baseIsFx = IsFxSoundDirectory(baseDir);

            string hwndDir;
            hotkeyHwnd = FindHotkeyWindow(baseIsFx ? baseDir : string.Empty, out pid, out hwndDir);

            if (baseIsFx) return baseDir;
            if (!string.IsNullOrEmpty(hwndDir) && Directory.Exists(hwndDir)) return NormalizeDir(hwndDir);
            return string.Empty;
        }

        public static string GetSettingsPath(string fxSoundDir)
        {
            if (string.IsNullOrEmpty(fxSoundDir)) return string.Empty;
            return Path.Combine(fxSoundDir, @"Data\FxSoundLL.settings");
        }

        public static FxSoundState ReadSettings(string settingsPath)
        {
            if (string.IsNullOrEmpty(settingsPath) || !File.Exists(settingsPath))
            {
                return null;
            }

            const int maxAttempts = 5;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    string xmlText;
                    DateTime lastWriteUtc;
                    using (FileStream fs = new FileStream(
                        settingsPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    {
                        lastWriteUtc = File.GetLastWriteTimeUtc(settingsPath);
                        using (StreamReader sr = new StreamReader(fs, Encoding.UTF8, true))
                        {
                            xmlText = sr.ReadToEnd();
                        }
                    }

                    if (string.IsNullOrWhiteSpace(xmlText))
                    {
                        if (attempt < maxAttempts - 1)
                        {
                            Thread.Sleep(25);
                            continue;
                        }
                        return null;
                    }

                    FxSoundState state = ParseSettingsXml(xmlText);
                    if (state != null)
                    {
                        state.SettingsPath = settingsPath;
                        state.LastWriteUtc = lastWriteUtc;
                        return state;
                    }
                }
                catch (IOException)
                {
                    if (attempt < maxAttempts - 1)
                    {
                        Thread.Sleep(25);
                        continue;
                    }
                }
                catch (XmlException)
                {
                    if (attempt < maxAttempts - 1)
                    {
                        Thread.Sleep(25);
                        continue;
                    }
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }

        public static FxSoundState ParseSettingsXml(string xmlText)
        {
            if (string.IsNullOrWhiteSpace(xmlText)) return null;

            XmlDocument doc = new XmlDocument();
            doc.XmlResolver = null;
            doc.LoadXml(xmlText);

            FxSoundState state = new FxSoundState();
            XmlNodeList values = doc.SelectNodes("/PROPERTIES/VALUE");
            if (values != null)
            {
                foreach (XmlNode node in values)
                {
                    if (node.Attributes == null) continue;
                    XmlAttribute nameAttr = node.Attributes["name"];
                    XmlAttribute valAttr = node.Attributes["val"];
                    if (nameAttr == null || valAttr == null) continue;

                    string key = nameAttr.Value;
                    string val = valAttr.Value;

                    if (string.Equals(key, "output_device_id", StringComparison.Ordinal))
                    {
                        state.OutputDeviceId = val;
                    }
                    else if (string.Equals(key, "output_device_name", StringComparison.Ordinal))
                    {
                        state.OutputDeviceName = val;
                    }
                    else if (string.Equals(key, "preset", StringComparison.Ordinal))
                    {
                        state.Preset = val;
                    }
                    else if (string.Equals(key, "power", StringComparison.Ordinal))
                    {
                        state.PowerOn = string.Equals(val, "1", StringComparison.Ordinal) ||
                                        string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }

            return state;
        }

        public static string ReadPresetNameFromFac(string facPath)
        {
            if (string.IsNullOrEmpty(facPath) || !File.Exists(facPath)) return string.Empty;

            try
            {
                byte[] bytes;
                using (FileStream fs = new FileStream(facPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    bytes = new byte[fs.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = fs.Read(bytes, offset, bytes.Length - offset);
                        if (read <= 0) break;
                        offset += read;
                    }
                }

                string text = DecodeFacBytes(bytes);
                using (StringReader sr = new StringReader(text))
                {
                    string line1 = sr.ReadLine();
                    string line2 = sr.ReadLine();
                    string line3 = sr.ReadLine();
                    if (line1 == null || line2 == null || line3 == null) return string.Empty;
                    return line3.Trim();
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string DecodeFacBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return string.Empty;

            // Check UTF-8 BOM
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }

            // Try strict UTF-8 first, fall back to GBK (936) if invalid UTF-8 bytes exist
            try
            {
                UTF8Encoding strictUtf8 = new UTF8Encoding(false, true);
                return strictUtf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                try
                {
                    return Encoding.GetEncoding(936).GetString(bytes);
                }
                catch
                {
                    return Encoding.Default.GetString(bytes);
                }
            }
        }

        public static List<string> LoadAvailablePresets(string fxSoundDir, string currentPreset, IEnumerable<string> extraNames)
        {
            List<string> result = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);

            if (!string.IsNullOrEmpty(fxSoundDir))
            {
                string factsoftDir = Path.Combine(fxSoundDir, "Factsoft");
                if (Directory.Exists(factsoftDir))
                {
                    List<string> factoryFiles = new List<string>(Directory.GetFiles(factsoftDir, "*.fac"));
                    factoryFiles.Sort(StringComparer.OrdinalIgnoreCase);
                    List<string> factoryNames = new List<string>();
                    foreach (string f in factoryFiles)
                    {
                        string name = ReadPresetNameFromFac(f);
                        if (!string.IsNullOrEmpty(name)) factoryNames.Add(name);
                    }
                    factoryNames.Sort(StringComparer.CurrentCultureIgnoreCase);
                    foreach (string name in factoryNames)
                    {
                        if (seen.Add(name)) result.Add(name);
                    }
                }

                string userPresetsDir = Path.Combine(fxSoundDir, @"Data\Presets");
                if (Directory.Exists(userPresetsDir))
                {
                    string[] userFiles = Directory.GetFiles(userPresetsDir, "*.fac");
                    List<string> userNames = new List<string>();
                    foreach (string f in userFiles)
                    {
                        string name = ReadPresetNameFromFac(f);
                        if (!string.IsNullOrEmpty(name)) userNames.Add(name);
                    }
                    userNames.Sort(StringComparer.CurrentCultureIgnoreCase);
                    foreach (string name in userNames)
                    {
                        if (seen.Add(name)) result.Add(name);
                    }
                }
            }

            if (!string.IsNullOrEmpty(currentPreset) && seen.Add(currentPreset.Trim()))
            {
                result.Add(currentPreset.Trim());
            }

            if (extraNames != null)
            {
                foreach (string extra in extraNames)
                {
                    string trimmed = (extra ?? string.Empty).Trim();
                    if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                    {
                        result.Add(trimmed);
                    }
                }
            }

            return result;
        }

        /// <summary>
        /// Predicts FxSound 1.2.9's live preset ring order:
        /// 1. Factsoft\Default.fac
        /// 2. Data\Presets\*.fac sorted by filename
        /// 3. Factsoft\*.fac (excluding Default.fac) sorted by filename
        /// </summary>
        public static List<string> BuildPredictedPresetOrder(string fxSoundDir)
        {
            List<string> order = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(fxSoundDir)) return order;

            string factsoftDir = Path.Combine(fxSoundDir, "Factsoft");
            string defaultFac = Path.Combine(factsoftDir, "Default.fac");
            if (File.Exists(defaultFac))
            {
                string defName = NormalizePresetName(ReadPresetNameFromFac(defaultFac));
                if (!string.IsNullOrEmpty(defName) && seen.Add(defName))
                {
                    order.Add(defName);
                }
            }

            string userDir = Path.Combine(fxSoundDir, @"Data\Presets");
            if (Directory.Exists(userDir))
            {
                List<string> userFiles = new List<string>(Directory.GetFiles(userDir, "*.fac"));
                userFiles.Sort(delegate(string a, string b)
                {
                    return string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
                });
                foreach (string f in userFiles)
                {
                    string name = NormalizePresetName(ReadPresetNameFromFac(f));
                    if (!string.IsNullOrEmpty(name) && seen.Add(name))
                    {
                        order.Add(name);
                    }
                }
            }

            if (Directory.Exists(factsoftDir))
            {
                List<string> factFiles = new List<string>(Directory.GetFiles(factsoftDir, "*.fac"));
                factFiles.Sort(delegate(string a, string b)
                {
                    return string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase);
                });
                foreach (string f in factFiles)
                {
                    if (string.Equals(Path.GetFileName(f), "Default.fac", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string name = NormalizePresetName(ReadPresetNameFromFac(f));
                    if (!string.IsNullOrEmpty(name) && seen.Add(name))
                    {
                        order.Add(name);
                    }
                }
            }

            return order;
        }

        public static bool ComputeShortestMove(
            string currentPreset,
            string targetPreset,
            IList<string> order,
            out int direction,
            out int steps)
        {
            direction = HotkeyNextPreset;
            steps = 0;
            if (order == null || order.Count < 2) return false;

            int curIdx = -1;
            int tgtIdx = -1;
            for (int i = 0; i < order.Count; i++)
            {
                if (curIdx < 0 && PresetNamesMatch(order[i], currentPreset))
                    curIdx = i;
                if (tgtIdx < 0 && PresetNamesMatch(order[i], targetPreset))
                    tgtIdx = i;
            }

            if (curIdx < 0 || tgtIdx < 0 || curIdx == tgtIdx) return false;

            int n = order.Count;
            int forwardSteps = (tgtIdx - curIdx + n) % n;
            int backwardSteps = (curIdx - tgtIdx + n) % n;
            if (backwardSteps < forwardSteps)
            {
                direction = HotkeyPreviousPreset;
                steps = backwardSteps;
            }
            else
            {
                direction = HotkeyNextPreset;
                steps = forwardSteps;
            }
            return true;
        }

        public static List<PlaybackDeviceInfo> EnumeratePlaybackDevices()
        {
            List<PlaybackDeviceInfo> list = new List<PlaybackDeviceInfo>();
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;

            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                int hr = enumerator.EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE_ACTIVE, out collection);
                if (hr != 0 || collection == null) return list;

                uint count;
                if (collection.GetCount(out count) != 0) return list;

                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    IPropertyStore props = null;
                    try
                    {
                        if (collection.Item(i, out device) != 0 || device == null) continue;

                        string id;
                        if (device.GetId(out id) != 0 || string.IsNullOrEmpty(id)) continue;

                        string friendlyName = id;
                        if (device.OpenPropertyStore(STGM_READ, out props) == 0 && props != null)
                        {
                            PROPERTYKEY key = PKEY_Device_FriendlyName;
                            PROPVARIANT pv;
                            if (props.GetValue(ref key, out pv) == 0)
                            {
                                try
                                {
                                    if (pv.vt == VT_LPWSTR && pv.p != IntPtr.Zero)
                                    {
                                        string s = Marshal.PtrToStringUni(pv.p);
                                        if (!string.IsNullOrEmpty(s)) friendlyName = s;
                                    }
                                }
                                finally
                                {
                                    PropVariantClear(ref pv);
                                }
                            }
                        }

                        // Exclude FxSound's own virtual playback endpoint
                        if (friendlyName.IndexOf("FxSound Audio Enhancer", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            continue;
                        }

                        list.Add(new PlaybackDeviceInfo(id, friendlyName));
                    }
                    finally
                    {
                        if (props != null) Marshal.ReleaseComObject(props);
                        if (device != null) Marshal.ReleaseComObject(device);
                    }
                }
            }
            catch
            {
                // Return whatever we gathered without crashing
            }
            finally
            {
                if (collection != null) Marshal.ReleaseComObject(collection);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }

            list.Sort(delegate(PlaybackDeviceInfo a, PlaybackDeviceInfo b)
            {
                return string.Compare(a.FriendlyName, b.FriendlyName, StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        public static int ChooseBestDirection(string currentPreset, string targetPreset, IList<string> knownOrder)
        {
            int direction;
            int steps;
            if (ComputeShortestMove(currentPreset, targetPreset, knownOrder, out direction, out steps))
            {
                return direction;
            }
            return HotkeyNextPreset;
        }

        public static PresetSwitchResult SwitchPresetSilently(
            IntPtr hotkeyHwnd,
            IntPtr mainHwnd,
            FxSoundUiSession uiSession,
            string fxSoundDir,
            string targetPreset,
            List<string> knownOrder,
            CancellationToken ct)
        {
            if (hotkeyHwnd == IntPtr.Zero || !IsWindow(hotkeyHwnd))
            {
                return new PresetSwitchResult(PresetSwitchStatus.NoWindow, 0, string.Empty, "未找到 FxSound 控制窗口。");
            }
            if (uiSession == null || mainHwnd == IntPtr.Zero || !IsWindow(mainHwnd))
            {
                return new PresetSwitchResult(PresetSwitchStatus.StalledOrNotReady, 0, string.Empty, "未找到 FxSound 主窗口 UI，已跳过切换以防误切。");
            }

            Func<bool> windowAlive = delegate { return IsWindow(hotkeyHwnd) && IsWindow(mainHwnd); };
            Func<FxSoundState> readLiveState = delegate
            {
                string preset;
                string devName;
                bool enabled;
                if (!uiSession.TryRead(mainHwnd, out preset, out devName, out enabled))
                {
                    return null;
                }
                FxSoundState st = new FxSoundState();
                st.FromLiveUi = true;
                st.Preset = preset;
                st.OutputDeviceName = devName;
                st.PowerOn = enabled;
                return st;
            };
            Func<int, bool> sendStep = delegate(int cmdId)
            {
                IntPtr res;
                IntPtr ok = SendMessageTimeoutW(
                    hotkeyHwnd,
                    WM_HOTKEY,
                    (IntPtr)cmdId,
                    IntPtr.Zero,
                    SMTO_ABORTIFHUNG,
                    1500,
                    out res);
                return ok != IntPtr.Zero;
            };
            Func<int, int, bool> sendBurst = delegate(int cmdId, int count)
            {
                // Post all WM_HOTKEY messages back-to-back into the queue.
                // In Win32, WM_PAINT is lowest priority and only runs after posted messages drain,
                // so FxSound repaints once directly onto the target preset with no visible cycling.
                for (int i = 0; i < count; i++)
                {
                    if (!PostMessageW(hotkeyHwnd, WM_HOTKEY, (IntPtr)cmdId, IntPtr.Zero))
                    {
                        return false;
                    }
                }
                return true;
            };

            List<string> predictedOrder = BuildPredictedPresetOrder(fxSoundDir);
            return SwitchPresetCore(
                targetPreset,
                knownOrder,
                predictedOrder,
                ct,
                windowAlive,
                readLiveState,
                sendStep,
                sendBurst,
                15,
                250,
                128);
        }

        /// <summary>
        /// Overload kept for unit tests that do not specify a predicted order or burst transport.
        /// </summary>
        public static PresetSwitchResult SwitchPresetCore(
            string targetPreset,
            List<string> knownOrder,
            CancellationToken ct,
            Func<bool> isAlive,
            Func<FxSoundState> readState,
            Func<int, bool> sendStep,
            int pollIntervalMs,
            int pollTimeoutMs,
            int maxSteps)
        {
            return SwitchPresetCore(targetPreset, knownOrder, null, ct, isAlive, readState, sendStep, null, pollIntervalMs, pollTimeoutMs, maxSteps);
        }

        /// <summary>
        /// Testable core preset-stepping algorithm with single-burst jump, shortest-path selection,
        /// live-UI verification, stall guard, and cycle protection.
        /// </summary>
        public static PresetSwitchResult SwitchPresetCore(
            string targetPreset,
            List<string> knownOrder,
            IList<string> fallbackOrder,
            CancellationToken ct,
            Func<bool> isAlive,
            Func<FxSoundState> readState,
            Func<int, bool> sendStep,
            Func<int, int, bool> sendBurst,
            int pollIntervalMs,
            int pollTimeoutMs,
            int maxSteps)
        {
            string normTarget = NormalizePresetName(targetPreset);
            if (string.IsNullOrEmpty(normTarget))
            {
                return new PresetSwitchResult(PresetSwitchStatus.TargetNotFound, 0, string.Empty, "目标预设名为空。");
            }

            if (isAlive != null && !isAlive())
            {
                return new PresetSwitchResult(PresetSwitchStatus.NoWindow, 0, string.Empty, "FxSound 未运行。");
            }

            FxSoundState initial = readState();
            if (initial == null || string.IsNullOrEmpty(NormalizePresetName(initial.Preset)))
            {
                return new PresetSwitchResult(PresetSwitchStatus.StalledOrNotReady, 0, string.Empty, "无法读取 FxSound 实时预设状态，已跳过切换以防误切。");
            }

            if (!initial.PowerOn)
            {
                return new PresetSwitchResult(PresetSwitchStatus.PowerOffDeferred, 0, initial.Preset, "FxSound 音效已关闭，等待开启后同步。");
            }

            if (PresetNamesMatch(initial.Preset, targetPreset))
            {
                return new PresetSwitchResult(PresetSwitchStatus.AlreadyMatched, 0, initial.Preset, "当前已是目标预设。");
            }

            string initialNorm = NormalizePresetName(initial.Preset);
            string currentPreset = initial.Preset;
            string currentNorm = initialNorm;
            int burstDirection = HotkeyNextPreset;
            int burstSteps = 0;
            bool usedKnownOrder = false;
            bool hasPlan = false;
            bool burstLandedOffTarget = false;

            if (knownOrder != null && ComputeShortestMove(initialNorm, normTarget, knownOrder, out burstDirection, out burstSteps))
            {
                usedKnownOrder = true;
                hasPlan = true;
            }
            else if (fallbackOrder != null && ComputeShortestMove(initialNorm, normTarget, fallbackOrder, out burstDirection, out burstSteps))
            {
                hasPlan = true;
            }

            // Fast path: single-burst PostMessage jump so FxSound paints once directly on target
            if (hasPlan && sendBurst != null && burstSteps >= 1 && burstSteps <= 64)
            {
                if (ct.IsCancellationRequested)
                {
                    return new PresetSwitchResult(PresetSwitchStatus.Cancelled, 0, currentPreset, "切换已取消。");
                }

                if (sendBurst(burstDirection, burstSteps))
                {
                    int totalWaitBudget = Math.Max(pollTimeoutMs, 250 + burstSteps * 40);
                    int settleBudget = Math.Max(pollIntervalMs * 4, 80);
                    int waited = 0;
                    int stableFor = 0;
                    string lastSeenPreset = currentPreset;
                    string lastSeenNorm = currentNorm;
                    bool everMoved = false;

                    while (true)
                    {
                        FxSoundState st = readState();
                        if (st != null)
                        {
                            if (!st.PowerOn)
                            {
                                return new PresetSwitchResult(PresetSwitchStatus.PowerOffDeferred, burstSteps, st.Preset, "FxSound 音效已关闭。");
                            }

                            string candNorm = NormalizePresetName(st.Preset);
                            if (!string.IsNullOrEmpty(candNorm))
                            {
                                if (PresetNamesMatch(st.Preset, targetPreset))
                                {
                                    return new PresetSwitchResult(PresetSwitchStatus.Switched, burstSteps, st.Preset, "已直达切换。");
                                }

                                if (!string.Equals(candNorm, lastSeenNorm, StringComparison.Ordinal))
                                {
                                    everMoved = !string.Equals(candNorm, initialNorm, StringComparison.Ordinal) || everMoved;
                                    lastSeenPreset = st.Preset;
                                    lastSeenNorm = candNorm;
                                    stableFor = 0;
                                }
                                else if (everMoved)
                                {
                                    stableFor += Math.Max(1, pollIntervalMs);
                                    if (stableFor >= settleBudget)
                                    {
                                        break;
                                    }
                                }
                            }
                        }

                        if (waited >= totalWaitBudget) break;
                        if (ct.IsCancellationRequested)
                        {
                            return new PresetSwitchResult(PresetSwitchStatus.Cancelled, burstSteps, lastSeenPreset, "切换已取消。");
                        }
                        if (pollIntervalMs > 0) Thread.Sleep(pollIntervalMs);
                        waited += Math.Max(1, pollIntervalMs);
                    }

                    if (!everMoved)
                    {
                        return new PresetSwitchResult(PresetSwitchStatus.StalledOrNotReady, 0, currentPreset, "预设未发生变化（可能音效已关闭、音频引擎未就绪或仅剩 1 个预设）。");
                    }

                    // Landed off-target (e.g., deleted factory presets shifted indices).
                    // Clear stale known order and seamlessly fall back to exact step-by-step correction.
                    if (usedKnownOrder && knownOrder != null)
                    {
                        knownOrder.Clear();
                    }
                    burstLandedOffTarget = true;
                    currentPreset = lastSeenPreset;
                    currentNorm = lastSeenNorm;
                    initialNorm = currentNorm;
                }
            }

            // Fallback path: verified step-by-step navigation (also learns real preset ring order).
            // Only reverse direction when a burst actually ran and landed off-target (overshoot from deleted presets).
            int direction = burstLandedOffTarget
                ? (burstDirection == HotkeyNextPreset ? HotkeyPreviousPreset : HotkeyNextPreset)
                : (hasPlan ? burstDirection : ChooseBestDirection(currentNorm, normTarget, fallbackOrder ?? knownOrder));
            HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
            visited.Add(currentNorm);

            List<string> observedSequence = new List<string>();
            observedSequence.Add(currentNorm);

            int stallCount = 0;
            bool anyStepSucceeded = false;
            bool fullCycleCompleted = false;

            for (int step = 1; step <= maxSteps; step++)
            {
                if (ct.IsCancellationRequested)
                {
                    return new PresetSwitchResult(PresetSwitchStatus.Cancelled, step - 1, currentPreset, "切换已取消。");
                }

                if (isAlive != null && !isAlive())
                {
                    return new PresetSwitchResult(PresetSwitchStatus.NoWindow, step - 1, currentPreset, "FxSound 已退出。");
                }

                if (!sendStep(direction))
                {
                    stallCount++;
                    if (!anyStepSucceeded || stallCount >= 2)
                    {
                        return new PresetSwitchResult(PresetSwitchStatus.StalledOrNotReady, step - 1, currentPreset, "FxSound 响应超时或未就绪。");
                    }
                    if (pollIntervalMs > 0) Thread.Sleep(pollIntervalMs);
                    continue;
                }

                string nextPreset = currentPreset;
                string nextNorm = currentNorm;
                int waited = 0;
                // Check immediately after synchronous sendStep before sleeping
                while (true)
                {
                    if (ct.IsCancellationRequested)
                    {
                        return new PresetSwitchResult(PresetSwitchStatus.Cancelled, step, nextPreset, "切换已取消。");
                    }

                    FxSoundState st = readState();
                    if (st != null)
                    {
                        if (!st.PowerOn)
                        {
                            return new PresetSwitchResult(PresetSwitchStatus.PowerOffDeferred, step, st.Preset, "FxSound 音效已关闭。");
                        }
                        string candNorm = NormalizePresetName(st.Preset);
                        if (!string.IsNullOrEmpty(candNorm) && !string.Equals(candNorm, currentNorm, StringComparison.Ordinal))
                        {
                            nextPreset = st.Preset;
                            nextNorm = candNorm;
                            break;
                        }
                    }

                    if (waited >= pollTimeoutMs) break;
                    if (pollIntervalMs > 0) Thread.Sleep(pollIntervalMs);
                    waited += Math.Max(1, pollIntervalMs);
                }

                if (string.Equals(nextNorm, currentNorm, StringComparison.Ordinal))
                {
                    stallCount++;
                    // On step 1, stop immediately so we never spam hotkeys if power is OFF or audio engine is not ready
                    if (!anyStepSucceeded || stallCount >= 2)
                    {
                        return new PresetSwitchResult(PresetSwitchStatus.StalledOrNotReady, step - 1, currentPreset, "预设未发生变化（可能音效已关闭、音频引擎未就绪或仅剩 1 个预设）。");
                    }
                    continue;
                }

                anyStepSucceeded = true;
                stallCount = 0;
                currentPreset = nextPreset;
                currentNorm = nextNorm;

                if (PresetNamesMatch(currentPreset, targetPreset))
                {
                    UpdateKnownOrderFromObservation(knownOrder, observedSequence, currentNorm, direction);
                    return new PresetSwitchResult(PresetSwitchStatus.Switched, step, currentPreset, "已切换。");
                }

                if (visited.Contains(currentNorm))
                {
                    if (string.Equals(currentNorm, initialNorm, StringComparison.Ordinal))
                    {
                        fullCycleCompleted = true;
                    }
                    break;
                }

                visited.Add(currentNorm);
                observedSequence.Add(currentNorm);
            }

            if (fullCycleCompleted && knownOrder != null && observedSequence.Count > 1)
            {
                if (direction == HotkeyPreviousPreset)
                {
                    observedSequence.Reverse();
                }
                knownOrder.Clear();
                knownOrder.AddRange(observedSequence);
            }

            return new PresetSwitchResult(
                PresetSwitchStatus.TargetNotFound,
                observedSequence.Count - 1,
                currentPreset,
                "在 FxSound 当前预设列表中未找到「" + targetPreset + "」（可能已被删除或改名）。");
        }

        private static void UpdateKnownOrderFromObservation(List<string> knownOrder, List<string> observed, string finalNorm, int direction)
        {
            if (knownOrder == null || observed == null || observed.Count == 0) return;
            List<string> seq = new List<string>(observed);
            seq.Add(finalNorm);
            if (direction == HotkeyPreviousPreset)
            {
                seq.Reverse();
            }

            if (knownOrder.Count == 0)
            {
                knownOrder.AddRange(seq);
                return;
            }

            for (int i = 0; i < seq.Count; i++)
            {
                if (!knownOrder.Contains(seq[i]))
                {
                    knownOrder.Add(seq[i]);
                }
            }
        }

        private static string NormalizeDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return string.Empty;
            try
            {
                return Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }
    }

    public class FxSoundUiSession
    {
        private readonly object _lock = new object();
        private IntPtr _hwnd = IntPtr.Zero;
        private AutomationElement _presetCombo;
        private AutomationElement _deviceCombo;

        public void Invalidate()
        {
            lock (_lock)
            {
                _hwnd = IntPtr.Zero;
                _presetCombo = null;
                _deviceCombo = null;
            }
        }

        public bool TryRead(IntPtr mainHwnd, out string preset, out string deviceName, out bool presetEnabled)
        {
            preset = string.Empty;
            deviceName = string.Empty;
            presetEnabled = false;

            if (mainHwnd == IntPtr.Zero) return false;

            lock (_lock)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        if (_hwnd != mainHwnd || _presetCombo == null || _deviceCombo == null)
                        {
                            if (!BindCombos(mainHwnd))
                            {
                                return false;
                            }
                        }

                        preset = ReadComboText(_presetCombo);
                        deviceName = ReadComboText(_deviceCombo);
                        presetEnabled = _presetCombo.Current.IsEnabled;
                        return !string.IsNullOrEmpty(preset) || !string.IsNullOrEmpty(deviceName);
                    }
                    catch
                    {
                        _hwnd = IntPtr.Zero;
                        _presetCombo = null;
                        _deviceCombo = null;
                    }
                }
            }

            return false;
        }

        private bool BindCombos(IntPtr mainHwnd)
        {
            AutomationElement win = AutomationElement.FromHandle(mainHwnd);
            if (win == null) return false;

            PropertyCondition cond = new PropertyCondition(
                AutomationElement.ControlTypeProperty,
                ControlType.ComboBox);
            AutomationElementCollection combos = win.FindAll(TreeScope.Descendants, cond);
            if (combos == null || combos.Count < 2) return false;

            List<AutomationElement> list = new List<AutomationElement>(combos.Count);
            for (int i = 0; i < combos.Count; i++)
            {
                list.Add(combos[i]);
            }

            bool hasValidRects = true;
            for (int i = 0; i < list.Count; i++)
            {
                Rect r = list[i].Current.BoundingRectangle;
                if (r.IsEmpty || double.IsNaN(r.Left) || double.IsInfinity(r.Left))
                {
                    hasValidRects = false;
                    break;
                }
            }

            if (hasValidRects)
            {
                list.Sort(delegate(AutomationElement a, AutomationElement b)
                {
                    return a.Current.BoundingRectangle.Left.CompareTo(b.Current.BoundingRectangle.Left);
                });
            }

            _hwnd = mainHwnd;
            _presetCombo = list[0];
            _deviceCombo = list[1];
            return true;
        }

        private static string ReadComboText(AutomationElement combo)
        {
            if (combo == null) return string.Empty;
            try
            {
                object patObj;
                if (combo.TryGetCurrentPattern(ValuePattern.Pattern, out patObj))
                {
                    ValuePattern vp = patObj as ValuePattern;
                    if (vp != null)
                    {
                        string val = vp.Current.Value;
                        if (!string.IsNullOrEmpty(val)) return val.Trim();
                    }
                }
            }
            catch { }

            string name = combo.Current.Name;
            return name != null ? name.Trim() : string.Empty;
        }
    }
}
