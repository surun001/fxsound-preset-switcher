using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace FxSoundDevicePresetSwitcher
{
    public class MonitorSnapshot
    {
        public bool FxSoundRunning { get; set; }
        public uint FxSoundPid { get; set; }
        public string FxSoundDir { get; set; }
        public string ConfigPath { get; set; }
        public FxSoundState State { get; set; }
        public bool Paused { get; set; }
        public string LastAction { get; set; }

        public MonitorSnapshot()
        {
            FxSoundDir = string.Empty;
            ConfigPath = string.Empty;
            LastAction = "就绪";
        }
    }

    public class PresetMonitorService : IDisposable
    {
        private readonly string _exeDir;
        private readonly object _syncLock = new object();
        private readonly object _workerLock = new object();
        private readonly FxSoundUiSession _uiSession = new FxSoundUiSession();

        private BindingConfig _config;
        private string _fxSoundDir = string.Empty;
        private string _configPath = string.Empty;
        private IntPtr _hotkeyHwnd = IntPtr.Zero;
        private IntPtr _mainHwnd = IntPtr.Zero;
        private uint _fxPid;

        private List<PlaybackDeviceInfo> _cachedDevices = new List<PlaybackDeviceInfo>();
        private DateTime _devicesCacheUtc = DateTime.MinValue;

        private FileSystemWatcher _watcher;
        private Timer _pollTimer;
        private CancellationTokenSource _activeSwitchCts;
        private volatile bool _disposed;
        private volatile bool _isTickRunning;

        // Tracking state
        private bool _initialized;
        private bool _wasFxRunning;
        private bool _lastPowerOn;
        private string _lastDeviceKey = string.Empty;
        private string _lastObservedPreset = string.Empty;
        private string _pendingSyncDeviceKey = string.Empty;
        private bool _pendingRetryOnStartup;
        private int _pendingRetryCount;
        private DateTime _nextRetryUtc = DateTime.MinValue;
        private string _lastAction = "等待检测...";
        private DateTime _lastKnownWriteUtc = DateTime.MinValue;

        public event Action<MonitorSnapshot> StateChanged;
        public event Action<string> LogAdded;

        private const int PollIntervalMs = 300;
        private const int MaxStartupRetries = 3;
        private const int DeviceCacheSeconds = 5;

        public PresetMonitorService(string exeDir)
        {
            _exeDir = exeDir ?? AppDomain.CurrentDomain.BaseDirectory;
            IntPtr hwnd;
            uint pid;
            _fxSoundDir = FxSoundInterop.ResolveFxSoundDirectory(_exeDir, out hwnd, out pid);
            _hotkeyHwnd = hwnd;
            _fxPid = pid;
            _mainHwnd = pid != 0 ? FxSoundInterop.FindMainWindow(pid) : IntPtr.Zero;
            _configPath = ConfigStore.ResolveConfigPath(_fxSoundDir, _exeDir);
            _config = ConfigStore.Load(_configPath);
        }

        public string FxSoundDir
        {
            get { lock (_syncLock) return _fxSoundDir; }
        }

        public string ConfigPath
        {
            get { lock (_syncLock) return _configPath; }
        }

        public BindingConfig GetConfigCopy()
        {
            lock (_syncLock)
            {
                BindingConfig copy = new BindingConfig();
                copy.Paused = _config.Paused;
                copy.KnownPresetOrder = new List<string>(_config.KnownPresetOrder);
                foreach (DeviceBinding b in _config.Bindings)
                {
                    DeviceBinding nb = new DeviceBinding();
                    nb.DeviceId = b.DeviceId;
                    nb.DeviceName = b.DeviceName;
                    nb.PresetName = b.PresetName;
                    copy.Bindings.Add(nb);
                }
                return copy;
            }
        }

        public void Start()
        {
            EnsureWatcher();
            _pollTimer = new Timer(OnPollTick, null, 100, PollIntervalMs);
            EmitLog("监听服务已启动（实时 UI 状态模式）。");
        }

        public void UpdateBindings(List<DeviceBinding> bindings, bool triggerSync)
        {
            string configPath;
            BindingConfig toSave;
            lock (_syncLock)
            {
                _config.Bindings = new List<DeviceBinding>();
                if (bindings != null)
                {
                    foreach (DeviceBinding b in bindings)
                    {
                        if (b == null || string.IsNullOrWhiteSpace(b.PresetName)) continue;
                        if (string.IsNullOrWhiteSpace(b.DeviceId) && string.IsNullOrWhiteSpace(b.DeviceName)) continue;
                        DeviceBinding nb = new DeviceBinding();
                        nb.DeviceId = (b.DeviceId ?? string.Empty).Trim();
                        nb.DeviceName = (b.DeviceName ?? string.Empty).Trim();
                        nb.PresetName = b.PresetName.Trim();
                        _config.Bindings.Add(nb);
                    }
                }
                configPath = _configPath;
                toSave = GetConfigCopy();
            }

            try
            {
                ConfigStore.Save(configPath, toSave);
                EmitLog("已保存绑定配置（共 " + toSave.Bindings.Count + " 项）。");
            }
            catch (Exception ex)
            {
                EmitLog("保存配置失败：" + ex.Message);
            }

            if (triggerSync)
            {
                RequestImmediateSync("手动保存并应用");
            }
        }

        public void SetPaused(bool paused)
        {
            string configPath;
            BindingConfig toSave;
            lock (_syncLock)
            {
                _config.Paused = paused;
                configPath = _configPath;
                toSave = GetConfigCopy();
                _lastAction = paused ? "已暂停监听" : "已恢复监听";
                if (paused)
                {
                    CancelActiveSwitch();
                }
            }

            try
            {
                ConfigStore.Save(configPath, toSave);
            }
            catch (Exception ex)
            {
                EmitLog("保存暂停状态失败：" + ex.Message);
            }

            EmitLog(paused ? "已暂停自动预设联动。" : "已恢复自动预设联动。");
            NotifySnapshot(null);

            if (!paused)
            {
                RequestImmediateSync("恢复监听");
            }
        }

        public void RequestImmediateSync(string reason)
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_disposed) return;
                lock (_workerLock)
                {
                    CheckAndSync(true, reason);
                }
            });
        }

        public MonitorSnapshot GetSnapshot()
        {
            string dir;
            string cfgPath;
            uint pid;
            IntPtr mainHwnd;
            bool paused;
            string lastAction;
            bool running;

            lock (_syncLock)
            {
                dir = _fxSoundDir;
                cfgPath = _configPath;
                pid = _fxPid;
                mainHwnd = _mainHwnd;
                paused = _config.Paused;
                lastAction = _lastAction;
                running = _hotkeyHwnd != IntPtr.Zero;
            }

            List<PlaybackDeviceInfo> devices = GetPlaybackDevicesCached(false);
            string settingsPath = !string.IsNullOrEmpty(dir) ? FxSoundInterop.GetSettingsPath(dir) : string.Empty;
            FxSoundState st = FxSoundInterop.ReadCombinedState(_uiSession, mainHwnd, settingsPath, devices);

            MonitorSnapshot snap = new MonitorSnapshot();
            snap.FxSoundRunning = running;
            snap.FxSoundPid = pid;
            snap.FxSoundDir = dir;
            snap.ConfigPath = cfgPath;
            snap.State = st;
            snap.Paused = paused;
            snap.LastAction = lastAction;
            return snap;
        }

        private List<PlaybackDeviceInfo> GetPlaybackDevicesCached(bool forceRefresh)
        {
            lock (_syncLock)
            {
                if (!forceRefresh && _cachedDevices.Count > 0 &&
                    (DateTime.UtcNow - _devicesCacheUtc).TotalSeconds < DeviceCacheSeconds)
                {
                    return _cachedDevices;
                }
            }

            List<PlaybackDeviceInfo> fresh = FxSoundInterop.EnumeratePlaybackDevices();
            lock (_syncLock)
            {
                _cachedDevices = fresh;
                _devicesCacheUtc = DateTime.UtcNow;
                return _cachedDevices;
            }
        }

        private void EnsureWatcher()
        {
            string dataDir = string.Empty;
            lock (_syncLock)
            {
                if (!string.IsNullOrEmpty(_fxSoundDir))
                {
                    dataDir = Path.Combine(_fxSoundDir, "Data");
                }
            }

            if (string.IsNullOrEmpty(dataDir) || !Directory.Exists(dataDir)) return;

            if (_watcher != null)
            {
                if (string.Equals(_watcher.Path, dataDir, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                DisposeWatcher();
            }

            try
            {
                FileSystemWatcher fsw = new FileSystemWatcher(dataDir, "FxSoundLL.settings");
                fsw.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime;
                fsw.Changed += OnSettingsFileEvent;
                fsw.Created += OnSettingsFileEvent;
                fsw.Renamed += OnSettingsFileEvent;
                fsw.EnableRaisingEvents = true;
                _watcher = fsw;
            }
            catch
            {
                // Fallback to polling timer if watcher fails
            }
        }

        private void DisposeWatcher()
        {
            if (_watcher != null)
            {
                try
                {
                    _watcher.EnableRaisingEvents = false;
                    _watcher.Changed -= OnSettingsFileEvent;
                    _watcher.Created -= OnSettingsFileEvent;
                    _watcher.Renamed -= OnSettingsFileEvent;
                    _watcher.Dispose();
                }
                catch { }
                _watcher = null;
            }
        }

        private void OnSettingsFileEvent(object sender, FileSystemEventArgs e)
        {
            if (_disposed) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (_disposed) return;
                lock (_workerLock)
                {
                    CheckAndSync(false, "配置文件变化");
                }
            });
        }

        private void OnPollTick(object state)
        {
            if (_disposed || _isTickRunning) return;
            _isTickRunning = true;
            try
            {
                lock (_workerLock)
                {
                    CheckAndSync(false, "定时检查");
                }
            }
            finally
            {
                _isTickRunning = false;
            }
        }

        private void CheckAndSync(bool forceSync, string reason)
        {
            if (_disposed) return;

            IntPtr hwnd;
            uint pid;
            string resolvedDir = FxSoundInterop.ResolveFxSoundDirectory(_exeDir, out hwnd, out pid);
            bool fxRunning = hwnd != IntPtr.Zero;
            IntPtr mainHwnd = fxRunning ? FxSoundInterop.FindMainWindow(pid) : IntPtr.Zero;

            string settingsPath = string.Empty;
            bool paused;
            bool dirChanged = false;

            lock (_syncLock)
            {
                if (!string.IsNullOrEmpty(resolvedDir) &&
                    !string.Equals(resolvedDir, _fxSoundDir, StringComparison.OrdinalIgnoreCase))
                {
                    _fxSoundDir = resolvedDir;
                    string newCfgPath = ConfigStore.ResolveConfigPath(_fxSoundDir, _exeDir);
                    if (!string.Equals(newCfgPath, _configPath, StringComparison.OrdinalIgnoreCase))
                    {
                        _configPath = newCfgPath;
                        _config = ConfigStore.Load(_configPath);
                    }
                    dirChanged = true;
                }

                _hotkeyHwnd = hwnd;
                _mainHwnd = mainHwnd;
                _fxPid = pid;
                paused = _config.Paused;
                settingsPath = FxSoundInterop.GetSettingsPath(_fxSoundDir);
            }

            if (dirChanged)
            {
                EnsureWatcher();
                EmitLog("已定位 FxSound 目录：" + resolvedDir);
            }
            else if (_watcher == null && !string.IsNullOrEmpty(resolvedDir))
            {
                EnsureWatcher();
            }

            bool fxJustStarted = fxRunning && (!_wasFxRunning || !_initialized);
            bool fxJustStopped = !fxRunning && _wasFxRunning;

            if (fxJustStopped)
            {
                CancelActiveSwitch();
                _uiSession.Invalidate();
                _pendingSyncDeviceKey = string.Empty;
                _pendingRetryOnStartup = false;
                _pendingRetryCount = 0;
                lock (_syncLock) { _lastAction = "FxSound 未运行"; }
                EmitLog("检测到 FxSound 已退出。");
                _wasFxRunning = false;
                _initialized = true;
                NotifySnapshot(null);
                return;
            }

            if (!_initialized)
            {
                _initialized = true;
                _wasFxRunning = fxRunning;
                if (!fxRunning)
                {
                    lock (_syncLock) { _lastAction = "等待 FxSound 启动"; }
                    NotifySnapshot(null);
                    return;
                }
            }

            if (fxJustStarted)
            {
                _wasFxRunning = true;
                _pendingRetryOnStartup = true;
                _pendingRetryCount = 0;
                _nextRetryUtc = DateTime.MinValue;
                EmitLog("检测到 FxSound 正在运行，准备校准当前设备预设。");
            }

            List<PlaybackDeviceInfo> devices = GetPlaybackDevicesCached(false);
            FxSoundState st = FxSoundInterop.ReadCombinedState(_uiSession, mainHwnd, settingsPath, devices);

            if (st == null)
            {
                NotifySnapshot(null);
                return;
            }

            // If live UI reports a device name we couldn't resolve to an ID, refresh device cache once
            if (st.FromLiveUi && !string.IsNullOrEmpty(st.OutputDeviceName) && string.IsNullOrEmpty(st.OutputDeviceId))
            {
                devices = GetPlaybackDevicesCached(true);
                st = FxSoundInterop.ReadCombinedState(_uiSession, mainHwnd, settingsPath, devices) ?? st;
            }

            string curDeviceKey = st.DeviceKey;
            bool deviceChanged = st.FromLiveUi &&
                                 !string.IsNullOrEmpty(curDeviceKey) &&
                                 !string.Equals(curDeviceKey, _lastDeviceKey, StringComparison.OrdinalIgnoreCase);
            bool powerTurnedOn = st.PowerOn && !_lastPowerOn;
            bool stateDirty = st.LastWriteUtc != _lastKnownWriteUtc ||
                              !string.Equals(st.Preset, _lastObservedPreset, StringComparison.Ordinal) ||
                              deviceChanged ||
                              st.PowerOn != _lastPowerOn;

            bool hasPendingForCurrent = !string.IsNullOrEmpty(_pendingSyncDeviceKey) &&
                                        string.Equals(_pendingSyncDeviceKey, curDeviceKey, StringComparison.OrdinalIgnoreCase);
            bool retryDue = hasPendingForCurrent && _pendingRetryOnStartup &&
                            _pendingRetryCount < MaxStartupRetries &&
                            DateTime.UtcNow >= _nextRetryUtc &&
                            st.PowerOn && st.FromLiveUi;

            if (st.FromLiveUi)
            {
                _lastPowerOn = st.PowerOn;
                _lastObservedPreset = st.Preset;
                _lastKnownWriteUtc = st.LastWriteUtc;
                if (!string.IsNullOrEmpty(curDeviceKey))
                {
                    _lastDeviceKey = curDeviceKey;
                }
            }

            bool shouldSync = forceSync || fxJustStarted || deviceChanged || (powerTurnedOn && hasPendingForCurrent) || retryDue;

            if (paused && !forceSync)
            {
                if (stateDirty) NotifySnapshot(st);
                return;
            }

            if (!shouldSync || !fxRunning)
            {
                if (stateDirty || fxJustStarted) NotifySnapshot(st);
                return;
            }

            // NEVER execute automatic preset stepping without live UI state!
            if (!st.FromLiveUi)
            {
                if (forceSync)
                {
                    string warn = "未能读取 FxSound 实时界面状态，已跳过自动切换以防误切。";
                    lock (_syncLock) { _lastAction = warn; }
                    EmitLog(warn);
                }
                NotifySnapshot(st);
                return;
            }

            // Brief debounce on device change so combo text settles cleanly
            if (deviceChanged && !forceSync)
            {
                Thread.Sleep(120);
                FxSoundState settled = FxSoundInterop.ReadCombinedState(_uiSession, mainHwnd, settingsPath, devices);
                if (settled != null && settled.FromLiveUi)
                {
                    st = settled;
                    curDeviceKey = st.DeviceKey;
                    _lastDeviceKey = curDeviceKey;
                    _lastObservedPreset = st.Preset;
                    _lastPowerOn = st.PowerOn;
                }
            }

            DeviceBinding binding;
            List<string> knownOrderCopy;
            int orderCountBefore;
            string configPath;
            BindingConfig configBefore;
            lock (_syncLock)
            {
                binding = ConfigStore.FindBinding(_config, st.OutputDeviceId, st.OutputDeviceName);
                knownOrderCopy = new List<string>(_config.KnownPresetOrder);
                orderCountBefore = knownOrderCopy.Count;
                configPath = _configPath;
                configBefore = _config;
            }

            string displayDev = !string.IsNullOrEmpty(st.OutputDeviceName) ? st.OutputDeviceName : curDeviceKey;

            if (binding == null)
            {
                _pendingSyncDeviceKey = string.Empty;
                _pendingRetryOnStartup = false;
                _pendingRetryCount = 0;
                if (deviceChanged || forceSync || fxJustStarted)
                {
                    string msg = "设备「" + displayDev + "」未绑定预设，保持不变。";
                    lock (_syncLock) { _lastAction = msg; }
                    if (deviceChanged || forceSync || fxJustStarted)
                    {
                        EmitLog(msg);
                    }
                }
                NotifySnapshot(st);
                return;
            }

            string targetPreset = binding.PresetName;
            if (FxSoundInterop.PresetNamesMatch(st.Preset, targetPreset))
            {
                _pendingSyncDeviceKey = string.Empty;
                _pendingRetryOnStartup = false;
                _pendingRetryCount = 0;
                if (deviceChanged || forceSync || fxJustStarted)
                {
                    string msg = "设备「" + displayDev + "」已是预设「" + targetPreset + "」。";
                    lock (_syncLock) { _lastAction = msg; }
                    EmitLog(msg);
                }
                NotifySnapshot(st);
                return;
            }

            if (!st.PowerOn)
            {
                _pendingSyncDeviceKey = curDeviceKey;
                _pendingRetryOnStartup = false;
                string msg = "音效已关闭，开启后将自动切至「" + targetPreset + "」。";
                lock (_syncLock) { _lastAction = msg; }
                if (deviceChanged || forceSync || fxJustStarted)
                {
                    EmitLog(msg);
                }
                NotifySnapshot(st);
                return;
            }

            // Execute silent switch strictly verified against live UI Automation state
            CancellationTokenSource cts = ReplaceActiveSwitchCts();
            string syncReason = forceSync ? reason : (deviceChanged ? "设备切换" : (fxJustStarted ? "启动校准" : (powerTurnedOn ? "音效开启校准" : "重试校准")));
            bool isStartupAttempt = fxJustStarted || retryDue;

            string fxDirForJump;
            lock (_syncLock)
            {
                fxDirForJump = _fxSoundDir;
            }
            string orderBeforeKey = string.Join("\u001F", knownOrderCopy.ToArray());
            PresetSwitchResult result = FxSoundInterop.SwitchPresetSilently(hwnd, mainHwnd, _uiSession, fxDirForJump, targetPreset, knownOrderCopy, cts.Token);
            string orderAfterKey = string.Join("\u001F", knownOrderCopy.ToArray());

            if (knownOrderCopy.Count > 0 && (!string.Equals(orderBeforeKey, orderAfterKey, StringComparison.Ordinal) || knownOrderCopy.Count != orderCountBefore))
            {
                BindingConfig toSave = null;
                lock (_syncLock)
                {
                    if (ReferenceEquals(_config, configBefore))
                    {
                        _config.KnownPresetOrder = knownOrderCopy;
                        toSave = GetConfigCopy();
                    }
                }
                if (toSave != null)
                {
                    try { ConfigStore.Save(configPath, toSave); } catch { }
                }
            }

            FxSoundState after = FxSoundInterop.ReadCombinedState(_uiSession, mainHwnd, settingsPath, devices) ?? st;
            if (after.FromLiveUi)
            {
                _lastObservedPreset = after.Preset;
                _lastPowerOn = after.PowerOn;
            }

            switch (result.Status)
            {
                case PresetSwitchStatus.Switched:
                    _pendingSyncDeviceKey = string.Empty;
                    _pendingRetryOnStartup = false;
                    _pendingRetryCount = 0;
                    string modeTag = result.Message != null && result.Message.IndexOf("直达", StringComparison.Ordinal) >= 0
                        ? "直达，" + result.Steps + "步"
                        : result.Steps + "步";
                    string okMsg = syncReason + "：" + displayDev + " → " + targetPreset + "（" + modeTag + "）";
                    lock (_syncLock) { _lastAction = okMsg; }
                    EmitLog(okMsg);
                    break;

                case PresetSwitchStatus.AlreadyMatched:
                    _pendingSyncDeviceKey = string.Empty;
                    _pendingRetryOnStartup = false;
                    _pendingRetryCount = 0;
                    break;

                case PresetSwitchStatus.PowerOffDeferred:
                    _pendingSyncDeviceKey = curDeviceKey;
                    _pendingRetryOnStartup = false;
                    lock (_syncLock) { _lastAction = result.Message; }
                    EmitLog(result.Message);
                    break;

                case PresetSwitchStatus.StalledOrNotReady:
                    _pendingSyncDeviceKey = curDeviceKey;
                    if (isStartupAttempt && _pendingRetryCount < MaxStartupRetries)
                    {
                        _pendingRetryOnStartup = true;
                        _pendingRetryCount++;
                        _nextRetryUtc = DateTime.UtcNow.AddSeconds(1.5);
                        lock (_syncLock) { _lastAction = result.Message; }
                        if (_pendingRetryCount == 1 || _pendingRetryCount >= MaxStartupRetries)
                        {
                            EmitLog(result.Message + "（启动重试 " + _pendingRetryCount + "/" + MaxStartupRetries + "）");
                        }
                    }
                    else
                    {
                        _pendingRetryOnStartup = false;
                        lock (_syncLock) { _lastAction = result.Message; }
                        EmitLog(result.Message);
                    }
                    break;

                case PresetSwitchStatus.TargetNotFound:
                    _pendingSyncDeviceKey = string.Empty;
                    _pendingRetryOnStartup = false;
                    _pendingRetryCount = 0;
                    lock (_syncLock) { _lastAction = result.Message; }
                    EmitLog(result.Message);
                    break;

                case PresetSwitchStatus.Cancelled:
                    break;

                default:
                    lock (_syncLock) { _lastAction = result.Message; }
                    break;
            }

            NotifySnapshot(after);
        }

        private CancellationTokenSource ReplaceActiveSwitchCts()
        {
            lock (_syncLock)
            {
                if (_activeSwitchCts != null)
                {
                    try { _activeSwitchCts.Cancel(); _activeSwitchCts.Dispose(); } catch { }
                }
                _activeSwitchCts = new CancellationTokenSource();
                return _activeSwitchCts;
            }
        }

        private void CancelActiveSwitch()
        {
            lock (_syncLock)
            {
                if (_activeSwitchCts != null)
                {
                    try { _activeSwitchCts.Cancel(); _activeSwitchCts.Dispose(); } catch { }
                    _activeSwitchCts = null;
                }
            }
        }

        private void NotifySnapshot(FxSoundState stateOverride)
        {
            Action<MonitorSnapshot> handler = StateChanged;
            if (handler == null) return;

            MonitorSnapshot snap = new MonitorSnapshot();
            lock (_syncLock)
            {
                snap.FxSoundRunning = _hotkeyHwnd != IntPtr.Zero;
                snap.FxSoundPid = _fxPid;
                snap.FxSoundDir = _fxSoundDir;
                snap.ConfigPath = _configPath;
                snap.Paused = _config.Paused;
                snap.LastAction = _lastAction;
            }
            snap.State = stateOverride;
            handler(snap);
        }

        private void EmitLog(string message)
        {
            Action<string> handler = LogAdded;
            if (handler != null)
            {
                string line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message;
                handler(line);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelActiveSwitch();
            DisposeWatcher();
            if (_pollTimer != null)
            {
                _pollTimer.Dispose();
                _pollTimer = null;
            }
        }
    }
}
