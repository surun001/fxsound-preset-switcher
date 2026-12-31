using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace FxSoundDevicePresetSwitcher.Tests
{
    static class Program
    {
        private static int _passed;
        private static int _failed;

        static int Main(string[] args)
        {
            string tempFactsoftDir = args.Length > 0 ? args[0] : string.Empty;

            RunTest("ParseSettingsXml with Chinese & escaped chars", TestParseSettingsXml);
            RunTest("PresetNamesMatch & NormalizePresetName (* suffix)", TestPresetNamesMatch);
            RunTest("ReadPresetNameFromFac with Factsoft + Chinese UTF-8", delegate { TestFacParsing(tempFactsoftDir); });
            RunTest("BuildPredictedPresetOrder matches FxSound 1.2.9 order", delegate { TestPredictedPresetOrder(tempFactsoftDir); });
            RunTest("ChooseBestDirection & ComputeShortestMove", TestChooseBestDirection);
            RunTest("SwitchPresetCore forward/backward/cycle/stall/poweroff", TestSwitchPresetCore);
            RunTest("SwitchPresetCore single-burst direct jump & self-healing", TestSwitchPresetBurst);
            RunTest("ConfigStore JSON round-trip with Chinese names", TestConfigRoundTrip);
            RunTest("ConfigStore FindBinding id priority & name fallback", TestFindBinding);
            RunTest("Live COM EnumeratePlaybackDevices (read-only)", TestLivePlaybackDevices);
            RunTest("Live ResolveFxSoundDirectory & FxSoundLLHotkeys (read-only)", TestLiveFxSoundDetection);
            RunTest("Live UIA FindMainWindow & FxSoundUiSession.TryRead (read-only)", TestLiveUiAutomationRead);

            Console.WriteLine();
            Console.WriteLine("Summary: " + _passed + " passed, " + _failed + " failed.");
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action action)
        {
            try
            {
                action();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void Assert(bool cond, string msg)
        {
            if (!cond) throw new Exception(msg);
        }

        private static void TestParseSettingsXml()
        {
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<PROPERTIES>\n" +
                "  <VALUE name=\"power\" val=\"1\"/>\n" +
                "  <VALUE name=\"preset\" val=\"三角洲 &amp; 听声辨位 &quot;A&quot;\"/>\n" +
                "  <VALUE name=\"output_device_id\" val=\"{0.0.0.00000000}.{abc-123}\"/>\n" +
                "  <VALUE name=\"output_device_name\" val=\"耳机 (HyperX Cloud III &amp; DTS)\"/>\n" +
                "</PROPERTIES>";

            FxSoundState st = FxSoundInterop.ParseSettingsXml(xml);
            Assert(st != null, "State should not be null");
            Assert(st.PowerOn, "PowerOn should be true");
            Assert(st.Preset == "三角洲 & 听声辨位 \"A\"", "Preset mismatch: " + st.Preset);
            Assert(st.OutputDeviceId == "{0.0.0.00000000}.{abc-123}", "DeviceId mismatch");
            Assert(st.OutputDeviceName == "耳机 (HyperX Cloud III & DTS)", "DeviceName mismatch");

            string xmlOff = "<PROPERTIES><VALUE name=\"power\" val=\"0\"/><VALUE name=\"preset\" val=\"General\"/></PROPERTIES>";
            FxSoundState stOff = FxSoundInterop.ParseSettingsXml(xmlOff);
            Assert(!stOff.PowerOn, "PowerOn should be false when val=0");
            Assert(stOff.Preset == "General", "Preset should be General");
        }

        private static void TestPresetNamesMatch()
        {
            Assert(FxSoundInterop.PresetNamesMatch("Default", "Default"), "Exact match failed");
            Assert(FxSoundInterop.PresetNamesMatch("TEST2 *", "TEST2"), "Star suffix match failed");
            Assert(FxSoundInterop.PresetNamesMatch("TEST2*", "TEST2"), "Tight star suffix match failed");
            Assert(FxSoundInterop.PresetNamesMatch("三角洲听声辨位 *", "三角洲听声辨位"), "Chinese star suffix match failed");
            Assert(!FxSoundInterop.PresetNamesMatch("Gaming", "General"), "Different names must not match");
            Assert(FxSoundInterop.NormalizePresetName("  TEST2 *  ") == "TEST2", "Normalize failed");
        }

        private static void TestFacParsing(string extractedDir)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "fxpreset_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string userDir = Path.Combine(tmp, @"Data\Presets");
                Directory.CreateDirectory(userDir);
                string cnFac = Path.Combine(userDir, "delta.fac");
                File.WriteAllText(cnFac, "CLASS1 : Effect Type\r\n9: Version\r\n三角洲 脚步声增强\r\n0: Double Params Flag\r\n", new UTF8Encoding(false));

                string cnName = FxSoundInterop.ReadPresetNameFromFac(cnFac);
                Assert(cnName == "三角洲 脚步声增强", "UTF-8 Chinese preset parse failed: " + cnName);

                string bomFac = Path.Combine(userDir, "bom.fac");
                File.WriteAllText(bomFac, "CLASS1 : Effect Type\n9: Version\n户外直播模式\n0: Double Params Flag\n", new UTF8Encoding(true));
                string bomName = FxSoundInterop.ReadPresetNameFromFac(bomFac);
                Assert(bomName == "户外直播模式", "UTF-8 BOM preset parse failed: " + bomName);

                if (!string.IsNullOrEmpty(extractedDir) && Directory.Exists(extractedDir))
                {
                    // Copy Factsoft into tmp
                    string dstFact = Path.Combine(tmp, "Factsoft");
                    Directory.CreateDirectory(dstFact);
                    string[] files = Directory.GetFiles(extractedDir, "*.fac");
                    Assert(files.Length >= 13, "Expected at least 13 factory .fac files, got " + files.Length);
                    foreach (string f in files)
                    {
                        File.Copy(f, Path.Combine(dstFact, Path.GetFileName(f)), true);
                    }

                    List<string> all = FxSoundInterop.LoadAvailablePresets(tmp, "不存在的当前预设", new string[] { "已绑定但被删的预设" });
                    Assert(all.Contains("General"), "Missing General");
                    Assert(all.Contains("Default"), "Missing Default");
                    Assert(all.Contains("Gaming"), "Missing Gaming");
                    Assert(all.Contains("三角洲 脚步声增强"), "Missing user Chinese preset");
                    Assert(all.Contains("不存在的当前预设"), "Missing current preset fallback");
                    Assert(all.Contains("已绑定但被删的预设"), "Missing bound preset fallback");
                    Console.WriteLine("  Loaded presets count: " + all.Count);
                }
            }
            finally
            {
                try { Directory.Delete(tmp, true); } catch { }
            }
        }

        private static void TestPredictedPresetOrder(string extractedDir)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "fxpred_test_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string userDir = Path.Combine(tmp, @"Data\Presets");
                Directory.CreateDirectory(userDir);
                File.WriteAllText(Path.Combine(userDir, "TEST2.fac"), "CLASS1\r\n9: Version\r\nTEST2\r\n", new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(userDir, "户外直播.fac"), "CLASS1\r\n9: Version\r\n户外直播\r\n", new UTF8Encoding(false));

                if (!string.IsNullOrEmpty(extractedDir) && Directory.Exists(extractedDir))
                {
                    string dstFact = Path.Combine(tmp, "Factsoft");
                    Directory.CreateDirectory(dstFact);
                    foreach (string f in Directory.GetFiles(extractedDir, "*.fac"))
                    {
                        File.Copy(f, Path.Combine(dstFact, Path.GetFileName(f)), true);
                    }

                    List<string> order = FxSoundInterop.BuildPredictedPresetOrder(tmp);
                    Assert(order.Count == 15, "Expected 15 presets in predicted order, got " + order.Count);
                    Assert(order[0] == "Default", "Index 0 should be Default, got " + order[0]);
                    Assert(order[1] == "TEST2", "Index 1 should be TEST2, got " + order[1]);
                    Assert(order[2] == "户外直播", "Index 2 should be 户外直播, got " + order[2]);
                    Assert(order[3] == "General", "Index 3 should be General (1.fac), got " + order[3]);
                    Assert(order[4] == "Movies", "Index 4 should be Movies (10.fac), got " + order[4]);
                    Assert(order[13] == "Bass Boost", "Index 13 should be Bass Boost (8.fac), got " + order[13]);
                    Assert(order[14] == "Streaming Video", "Index 14 should be Streaming Video (9.fac), got " + order[14]);

                    int dir;
                    int steps;
                    bool ok = FxSoundInterop.ComputeShortestMove("TEST2", "Bass Boost", order, out dir, out steps);
                    Assert(ok, "ComputeShortestMove should succeed");
                    Assert(dir == FxSoundInterop.HotkeyPreviousPreset, "TEST2->Bass Boost should go Previous (1004)");
                    Assert(steps == 3, "TEST2->Bass Boost should take 3 steps, got " + steps);
                }
            }
            finally
            {
                try { Directory.Delete(tmp, true); } catch { }
            }
        }

        private static void TestSwitchPresetBurst()
        {
            List<string> fullRing = new List<string>(new string[] {
                "Default", "TEST2", "户外直播", "General", "Movies", "TV",
                "Transcription", "Music", "Voice", "Volume Boost", "Gaming",
                "Classic Processing", "Light Processing", "Bass Boost", "Streaming Video"
            });

            // 1. Exact predicted jump: TEST2(1) -> Bass Boost(13) in 1 burst of (1004, 3), 0 step calls!
            int idx = 1;
            int burstCalls = 0;
            int lastBurstDir = 0;
            int lastBurstCount = 0;
            int stepCalls = 0;
            Func<FxSoundState> read = delegate
            {
                FxSoundState s = new FxSoundState();
                s.PowerOn = true;
                s.Preset = fullRing[idx];
                return s;
            };
            Func<int, bool> sendStep = delegate(int cmd)
            {
                stepCalls++;
                if (cmd == FxSoundInterop.HotkeyNextPreset) idx = (idx + 1) % fullRing.Count;
                else idx = (idx - 1 + fullRing.Count) % fullRing.Count;
                return true;
            };
            Func<int, int, bool> sendBurst = delegate(int cmd, int count)
            {
                burstCalls++;
                lastBurstDir = cmd;
                lastBurstCount = count;
                for (int k = 0; k < count; k++)
                {
                    if (cmd == FxSoundInterop.HotkeyNextPreset) idx = (idx + 1) % fullRing.Count;
                    else idx = (idx - 1 + fullRing.Count) % fullRing.Count;
                }
                return true;
            };

            PresetSwitchResult r1 = FxSoundInterop.SwitchPresetCore(
                "Bass Boost", new List<string>(), fullRing, CancellationToken.None,
                delegate { return true; }, read, sendStep, sendBurst, 0, 20, 50);
            Assert(r1.Status == PresetSwitchStatus.Switched, "r1 burst should succeed, got " + r1.Status);
            Assert(r1.Steps == 3, "r1 burst steps should be 3, got " + r1.Steps);
            Assert(burstCalls == 1, "sendBurst should be called once");
            Assert(lastBurstDir == FxSoundInterop.HotkeyPreviousPreset && lastBurstCount == 3, "Expected (1004, 3)");
            Assert(stepCalls == 0, "sendStep should not be called on exact burst hit");
            Assert(fullRing[idx] == "Bass Boost", "Should land on Bass Boost");

            // 2. Self-healing when user deleted a preset (real ring missing "TV")
            List<string> realRing = new List<string>(fullRing);
            realRing.Remove("TV");
            int realIdx = 1; // TEST2
            stepCalls = 0;
            Func<FxSoundState> readReal = delegate
            {
                FxSoundState s = new FxSoundState();
                s.PowerOn = true;
                s.Preset = realRing[realIdx];
                return s;
            };
            Func<int, bool> stepReal = delegate(int cmd)
            {
                stepCalls++;
                if (cmd == FxSoundInterop.HotkeyNextPreset) realIdx = (realIdx + 1) % realRing.Count;
                else realIdx = (realIdx - 1 + realRing.Count) % realRing.Count;
                return true;
            };
            Func<int, int, bool> burstReal = delegate(int cmd, int count)
            {
                for (int k = 0; k < count; k++)
                {
                    if (cmd == FxSoundInterop.HotkeyNextPreset) realIdx = (realIdx + 1) % realRing.Count;
                    else realIdx = (realIdx - 1 + realRing.Count) % realRing.Count;
                }
                return true;
            };
            List<string> staleKnown = new List<string>(fullRing);
            PresetSwitchResult r2 = FxSoundInterop.SwitchPresetCore(
                "Music", staleKnown, null, CancellationToken.None,
                delegate { return true; }, readReal, stepReal, burstReal, 0, 20, 50);
            Assert(r2.Status == PresetSwitchStatus.Switched, "r2 self-heal should succeed, got " + r2.Status);
            Assert(realRing[realIdx] == "Music", "r2 should land exactly on Music, landed on " + realRing[realIdx]);
            Assert(stepCalls == 1, "r2 should self-heal in 1 corrective step, took " + stepCalls);

            // 3. Stall guard on burst => returns StalledOrNotReady with 0 fallback steps
            stepCalls = 0;
            int noMoveIdx = 1;
            PresetSwitchResult r3 = FxSoundInterop.SwitchPresetCore(
                "Bass Boost", fullRing, null, CancellationToken.None,
                delegate { return true; },
                delegate { FxSoundState s = new FxSoundState(); s.PowerOn = true; s.Preset = fullRing[noMoveIdx]; return s; },
                delegate { stepCalls++; return true; },
                delegate { return true; },
                0, 10, 50);
            Assert(r3.Status == PresetSwitchStatus.StalledOrNotReady, "r3 should stall cleanly");
            Assert(stepCalls == 0, "r3 must not fall back to stepping when burst didn't move preset");
        }

        private static void TestChooseBestDirection()
        {
            List<string> order = new List<string>(new string[] { "A", "B", "C", "D", "E", "F" });
            Assert(FxSoundInterop.ChooseBestDirection("A", "B", order) == FxSoundInterop.HotkeyNextPreset, "A->B should go next");
            Assert(FxSoundInterop.ChooseBestDirection("A", "C", order) == FxSoundInterop.HotkeyNextPreset, "A->C should go next");
            Assert(FxSoundInterop.ChooseBestDirection("A", "F", order) == FxSoundInterop.HotkeyPreviousPreset, "A->F should go prev");
            Assert(FxSoundInterop.ChooseBestDirection("A", "E", order) == FxSoundInterop.HotkeyPreviousPreset, "A->E should go prev");
            Assert(FxSoundInterop.ChooseBestDirection("A", "Z", order) == FxSoundInterop.HotkeyNextPreset, "Unknown target should default next");
        }

        private static void TestSwitchPresetCore()
        {
            List<string> ring = new List<string>(new string[] { "General", "Gaming", "Music", "Voice", "三角洲" });
            int idx = 0;
            bool power = true;
            List<int> sentCmds = new List<int>();

            Func<FxSoundState> read = delegate
            {
                FxSoundState s = new FxSoundState();
                s.PowerOn = power;
                s.Preset = ring[idx];
                return s;
            };
            Func<int, bool> step = delegate(int cmd)
            {
                sentCmds.Add(cmd);
                if (cmd == FxSoundInterop.HotkeyNextPreset) idx = (idx + 1) % ring.Count;
                else if (cmd == FxSoundInterop.HotkeyPreviousPreset) idx = (idx - 1 + ring.Count) % ring.Count;
                return true;
            };

            // 1. Shortest path backward: General(0) -> 三角洲(4) in 1 step!
            List<string> known = new List<string>(ring);
            PresetSwitchResult r1 = FxSoundInterop.SwitchPresetCore("三角洲", known, CancellationToken.None, delegate { return true; }, read, step, 0, 10, 20);
            Assert(r1.Status == PresetSwitchStatus.Switched, "r1 should switch");
            Assert(r1.Steps == 1, "r1 should take 1 step, took " + r1.Steps);
            Assert(sentCmds[0] == FxSoundInterop.HotkeyPreviousPreset, "r1 should use Previous hotkey");

            // 2. Already matched
            PresetSwitchResult r2 = FxSoundInterop.SwitchPresetCore("三角洲", known, CancellationToken.None, delegate { return true; }, read, step, 0, 10, 20);
            Assert(r2.Status == PresetSwitchStatus.AlreadyMatched, "r2 should already match");

            // 3. Target missing => cycle protection lands cleanly back on original preset AND learns full order
            idx = 0;
            List<string> learned = new List<string>();
            PresetSwitchResult r3 = FxSoundInterop.SwitchPresetCore("不存在的预设", learned, CancellationToken.None, delegate { return true; }, read, step, 0, 10, 50);
            Assert(r3.Status == PresetSwitchStatus.TargetNotFound, "r3 should report TargetNotFound, got " + r3.Status);
            Assert(idx == 0, "r3 should land back on original preset index 0, landed on " + idx);
            Assert(learned.Count == ring.Count, "r3 should learn full order count " + ring.Count + ", got " + learned.Count);

            // 4. Stalled on step 1 => stops immediately after 1 attempt without spamming
            int stallSteps = 0;
            PresetSwitchResult r4 = FxSoundInterop.SwitchPresetCore("Music", new List<string>(), CancellationToken.None, delegate { return true; }, read, delegate { stallSteps++; return true; }, 0, 10, 50);
            Assert(r4.Status == PresetSwitchStatus.StalledOrNotReady, "r4 should report StalledOrNotReady");
            Assert(stallSteps == 1, "r4 should stop immediately after 1 stalled first attempt, got " + stallSteps);

            // 5. Power off => deferred without sending WM_HOTKEY
            power = false;
            sentCmds.Clear();
            PresetSwitchResult r5 = FxSoundInterop.SwitchPresetCore("Music", known, CancellationToken.None, delegate { return true; }, read, step, 0, 10, 20);
            Assert(r5.Status == PresetSwitchStatus.PowerOffDeferred, "r5 should report PowerOffDeferred");
            Assert(sentCmds.Count == 0, "r5 must not send any hotkey while power is off");
        }

        private static void TestConfigRoundTrip()
        {
            string tmp = Path.Combine(Path.GetTempPath(), "fxcfg_test_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                BindingConfig cfg = new BindingConfig();
                cfg.Paused = true;
                cfg.KnownPresetOrder.Add("General");
                cfg.KnownPresetOrder.Add("三角洲听声辨位");

                DeviceBinding b1 = new DeviceBinding();
                b1.DeviceId = "{0.0.0.00000000}.{1111}";
                b1.DeviceName = "耳机 (飓风3)";
                b1.PresetName = "三角洲听声辨位";
                cfg.Bindings.Add(b1);

                ConfigStore.Save(tmp, cfg);
                string raw = File.ReadAllText(tmp, Encoding.UTF8);
                Assert(raw.Contains("飓风3"), "JSON should keep readable Chinese chars");
                Assert(raw.Contains("三角洲听声辨位"), "JSON should keep readable Chinese preset name");

                BindingConfig loaded = ConfigStore.Load(tmp);
                Assert(loaded.Paused, "Paused should round-trip");
                Assert(loaded.Bindings.Count == 1, "Bindings count mismatch");
                Assert(loaded.Bindings[0].DeviceId == b1.DeviceId, "DeviceId mismatch");
                Assert(loaded.Bindings[0].DeviceName == b1.DeviceName, "DeviceName mismatch");
                Assert(loaded.Bindings[0].PresetName == b1.PresetName, "PresetName mismatch");
                Assert(loaded.KnownPresetOrder.Count == 2, "KnownPresetOrder mismatch");
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }

        private static void TestFindBinding()
        {
            BindingConfig cfg = new BindingConfig();
            DeviceBinding b = new DeviceBinding();
            b.DeviceId = "{0.0.0.00000000}.{AAAA}";
            b.DeviceName = "扬声器 (Realtek)";
            b.PresetName = "Music";
            cfg.Bindings.Add(b);

            Assert(ConfigStore.FindBinding(cfg, "{0.0.0.00000000}.{aaaa}", "Other") != null, "Case-insensitive ID match failed");
            Assert(ConfigStore.FindBinding(cfg, "{0.0.0.00000000}.{BBBB}", "扬声器 (Realtek)") != null, "Name fallback match failed");
            Assert(ConfigStore.FindBinding(cfg, "{0.0.0.00000000}.{BBBB}", "Unknown") == null, "Should not match unrelated device");
        }

        private static void TestLivePlaybackDevices()
        {
            List<PlaybackDeviceInfo> devs = FxSoundInterop.EnumeratePlaybackDevices();
            Console.WriteLine("  Active playback devices (excluding FxSound virtual): " + devs.Count);
            foreach (PlaybackDeviceInfo d in devs)
            {
                Assert(d.FriendlyName.IndexOf("FxSound Audio Enhancer", StringComparison.OrdinalIgnoreCase) < 0,
                    "FxSound virtual device should have been filtered out");
                Console.WriteLine("    - " + d.FriendlyName + "  [" + d.DeviceId + "]");
            }
        }

        private static void TestLiveFxSoundDetection()
        {
            IntPtr hwnd;
            uint pid;
            string dir = FxSoundInterop.ResolveFxSoundDirectory(@"C:\NonExistentDir", out hwnd, out pid);
            Console.WriteLine("  FxSoundLLHotkeys HWND: 0x" + hwnd.ToInt64().ToString("X") + ", PID: " + pid + ", Dir: " + dir);
            Assert(hwnd != IntPtr.Zero, "Expected to detect live FxSoundLLHotkeys window");
            Assert(!string.IsNullOrEmpty(dir), "Expected to resolve live FxSound directory");

            string settingsPath = FxSoundInterop.GetSettingsPath(dir);
            FxSoundState st = FxSoundInterop.ReadSettings(settingsPath);
            Assert(st != null, "Expected to read live FxSoundLL.settings at " + settingsPath);
            Console.WriteLine("  Disk settings -> PowerOn=" + st.PowerOn + ", Preset=" + st.Preset + ", Device=" + st.OutputDeviceName + " (" + st.OutputDeviceId + ")");
        }

        private static void TestLiveUiAutomationRead()
        {
            IntPtr hotkeyHwnd;
            uint pid;
            string dir = FxSoundInterop.ResolveFxSoundDirectory(@"C:\NonExistentDir", out hotkeyHwnd, out pid);
            Assert(pid != 0, "Expected running FxSound PID");
            IntPtr mainHwnd = FxSoundInterop.FindMainWindow(pid);
            Console.WriteLine("  MainWindow HWND: 0x" + mainHwnd.ToInt64().ToString("X"));
            Assert(mainHwnd != IntPtr.Zero, "Expected to find FxSound main window via FindMainWindow");

            FxSoundUiSession session = new FxSoundUiSession();
            string preset;
            string devName;
            bool enabled;
            bool ok = session.TryRead(mainHwnd, out preset, out devName, out enabled);
            Console.WriteLine("  Live UIA -> ok=" + ok + ", Preset='" + preset + "', Device='" + devName + "', Enabled=" + enabled);
            Assert(ok, "Expected live UIA TryRead to succeed");
            Assert(!string.IsNullOrEmpty(preset), "Expected non-empty live preset");
            Assert(!string.IsNullOrEmpty(devName), "Expected non-empty live device name");
        }
    }
}
