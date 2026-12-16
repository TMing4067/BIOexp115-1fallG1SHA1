// 遊戲開啟時自動啟動外部 Python 橋接程式，遊戲結束時請它收尾。子類別：
//   EegBridgeLauncher   brainlink_focus/game_bridge.py   (BrainLink 頭戴 → 專注度、眨眼)
//   HandBridgeLauncher  hand_unity_bridge/hand_bridge.py (攝影機手部追蹤 → 瞄準)
//   EcgBridgeLauncher   ecg_unity_bridge/run.py          (ECG → 心跳)
// 子類別只提供資料夾 / 腳本名稱、命令列參數、「已連上」的判斷與 quit 的送法。
//
// 共同行為：
//   - 先等 existingBridgeWait 秒：期間若已收到同類程式的訊息 (已手動執行)，就不再啟動。
//   - 傳 --parent-pid <遊戲 PID>：遊戲當掉或被強制關閉時，程式也會自行結束。
//   - 程式意外結束時自動重新啟動 (maxAutoRestarts 次，間隔 5 秒)，之後 State = Failed，可呼叫 Retry()。
//   - 遊戲結束時先送 quit 讓它正常收尾 (釋放序列埠 / 攝影機、寫完紀錄)，5 秒內沒結束才強制結束。
//   - 程式輸出寫在 <資料夾>/outputs/<LogName>。
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace BciDarts
{
    public abstract class BridgeLauncher : MonoBehaviour
    {
        public BioSignalHub hub;
        public UdpSignalReceiver udp;
        [Tooltip("先等這麼久 (秒)：期間若已收到同類程式的訊息 (已手動執行)，就不再啟動")]
        public float existingBridgeWait = 1.5f;
        [Tooltip("程式意外結束時自動重新啟動的次數 (之後要手動重試)")]
        public int maxAutoRestarts = 3;

        public enum Phase { Idle, Starting, Running, External, Failed }
        public Phase State { get; private set; } = Phase.Idle;
        /// <summary>給 HUD 的說明 (尚未收到程式的狀態時顯示)；"" = 沒有要說明的。</summary>
        public string Status { get { return statusText != null ? statusText() : ""; } }
        /// <summary>已排定稍後自動重新啟動 (Status 是「…重新啟動…」)。</summary>
        public bool RestartScheduled { get; private set; }
        System.Func<string> statusText;   // 中英文切換：顯示時才依目前語言產生
        /// <summary>這個元件啟動的程式正在執行。</summary>
        public bool Running { get { return proc != null && !HasExited(proc); } }

        // ---------- 子類別提供 ----------

        /// <summary>HUD 訊息裡的名稱，例如 "EEG 程式"。</summary>
        protected abstract string DisplayName { get; }
        /// <summary>自動尋找的資料夾名稱，例如 "brainlink_focus"。</summary>
        protected abstract string FolderName { get; }
        /// <summary>Inspector 指定的資料夾 ("" = 自動尋找) 與該欄位在 DartsGame 的名稱 (錯誤訊息用)。</summary>
        protected abstract string FolderSetting { get; }
        protected abstract string FolderSettingName { get; }
        /// <summary>要執行的腳本 (在資料夾內)，例如 "game_bridge.py"。</summary>
        protected abstract string ScriptName { get; }
        /// <summary>outputs/ 下的紀錄檔名稱。</summary>
        protected abstract string LogName { get; }
        /// <summary>已收到這個程式的狀態訊息 (而且還沒結束)。</summary>
        protected abstract bool Connected { get; }
        /// <summary>透過 UDP 回傳 quit；送出成功回傳 true。</summary>
        protected abstract bool AskToQuit();
        /// <summary>腳本名稱之後的命令列參數。</summary>
        protected abstract string ScriptArguments(int udpPort, int gamePid);
        /// <summary>啟動中顯示的文字。</summary>
        protected virtual string StartingText { get { return L.T("啟動" + DisplayName + "中…", "Starting " + DisplayName + "…"); } }
        /// <summary>放棄自動重新啟動後，加在錯誤訊息後面的提示，例如 "。檢查後在主選單按 E 重試"。</summary>
        protected virtual string RetryHint { get { return ""; } }
        /// <summary>資料夾沒有 .venv 時，改用系統的 Python 3 (程式只需要標準函式庫時)。</summary>
        protected virtual bool AllowSystemPython { get { return false; } }

        Process proc;
        bool stopping;
        int restarts;
        string folder, python, pythonPrefix;
        StreamWriter log;
        readonly object logLock = new object();
        volatile string lastError = "";

        IEnumerator Start()
        {
            yield return new WaitForSecondsRealtime(existingBridgeWait);
            if (hub != null && Connected)
            {
                State = Phase.External;     // 已手動執行 (例如 run_windows.cmd)
                statusText = null;
                yield break;
            }
            Launch();
        }

        /// <summary>啟動 (或在失敗後重新啟動) 程式。成功送出啟動指令時回傳 true。</summary>
        public bool Launch()
        {
            if (stopping || Running || State == Phase.External) return Running;
            if (udp != null && !udp.Listening) return Fail("UDP 埠 " + udp.port + " 無法開啟 (遊戲是否開了兩個？)", "Cannot open UDP port " + udp.port + " (is the game running twice?)");
            if (!Locate()) return false;
            try
            {
                OpenLog();
                ProcessStartInfo psi = new ProcessStartInfo(python)
                {
                    Arguments = pythonPrefix + "-u " + Quote(Path.Combine(folder, ScriptName)) + " " +
                                ScriptArguments(udp != null ? udp.port : 5005, Process.GetCurrentProcess().Id),
                    WorkingDirectory = folder,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                };
                psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                psi.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
                Write("> " + psi.FileName + " " + psi.Arguments);
                lastError = "";
                Process p = new Process { StartInfo = psi, EnableRaisingEvents = true };
                p.OutputDataReceived += (s, e) => OnLine(e.Data, false);
                p.ErrorDataReceived += (s, e) => OnLine(e.Data, true);
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                proc = p;
                State = Phase.Starting;
                RestartScheduled = false;
                statusText = () => StartingText;
                return true;
            }
            catch (Exception e)
            {
                return Fail("無法啟動 Python：" + e.Message, "Cannot start Python: " + e.Message);
            }
        }

        /// <summary>失敗 (放棄自動重新啟動) 後手動重試。</summary>
        public bool Retry()
        {
            if (State != Phase.Failed) return false;
            restarts = 0;
            return Launch();
        }

        void Update()
        {
            if (proc == null || stopping) return;
            if (!HasExited(proc))
            {
                if (State == Phase.Starting && hub != null && Connected)
                {
                    State = Phase.Running;
                    statusText = null;
                }
                return;
            }
            int code = SafeExitCode(proc);
            proc.Dispose();
            proc = null;
            string err = lastError;
            Write("[game] " + ScriptName + " exited (" + code + ")");
            if (restarts < maxAutoRestarts)
            {
                restarts++;
                statusText = () => L.T(DisplayName + "已結束 (" + Why(err, code) + ")，5 秒後重新啟動…",
                                       DisplayName + " exited (" + Why(err, code) + "), restarting in 5 s…");
                RestartScheduled = true;
                State = Phase.Failed;
                StartCoroutine(RestartLater(5f));
            }
            else Fail(DisplayName + "已結束 (" + Why(err, code) + ")" + RetryHint, null,
                      () => DisplayName + L.T("已結束 (", " exited (") + Why(err, code) + ")" + RetryHint);
        }

        IEnumerator RestartLater(float seconds)
        {
            yield return new WaitForSecondsRealtime(seconds);
            if (!stopping && proc == null && State == Phase.Failed) Launch();
        }

        // ------------------------------------------------------------ 結束

        void OnApplicationQuit() { Stop(); }
        void OnDestroy() { Stop(); }

        /// <summary>送 quit 讓程式正常收尾，逾時才強制結束。</summary>
        public void Stop()
        {
            if (stopping) return;
            stopping = true;
            if (proc != null)
            {
                try
                {
                    bool asked = udp != null && AskToQuit();
                    if (!asked || !proc.WaitForExit(5000)) KillTree(proc);
                    else proc.WaitForExit();     // 讓輸出讀完
                }
                catch (Exception e) { Debug.LogWarning("[BciDarts] 結束 " + ScriptName + " 失敗：" + e.Message); }
                try { proc.Dispose(); } catch (Exception) { }
                proc = null;
            }
            lock (logLock)
            {
                if (log != null) { log.Dispose(); log = null; }
            }
        }

        static bool IsWindows
        {
            get { return Application.platform == RuntimePlatform.WindowsPlayer || Application.platform == RuntimePlatform.WindowsEditor; }
        }

        static void KillTree(Process p)
        {
            if (HasExited(p)) return;
            // Windows 的 .venv\Scripts\python.exe 與 py.exe 會再啟動真正的 python.exe，要連子行程一起結束
            if (IsWindows)
            {
                try
                {
                    using (Process k = Process.Start(new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F")
                           { UseShellExecute = false, CreateNoWindow = true }))
                        k.WaitForExit(3000);
                }
                catch (Exception) { }
            }
            try { if (!HasExited(p)) p.Kill(); } catch (Exception) { }
        }

        // ------------------------------------------------------------ 尋找資料夾與 Python

        bool Locate()
        {
            folder = FindFolder();
            if (folder == null)
                return Fail("找不到 " + FolderName + " 資料夾 (請放在 BCI_Darts 旁邊，或在 DartsGame 設定 " + FolderSettingName + ")",
                            "Folder " + FolderName + " not found (put it next to BCI_Darts, or set " + FolderSettingName + " on DartsGame)");
            pythonPrefix = "";
            string[] venv = IsWindows
                ? new[] { Path.Combine(folder, ".venv", "Scripts", "python.exe") }
                : new[] { Path.Combine(folder, ".venv", "bin", "python3"), Path.Combine(folder, ".venv", "bin", "python") };
            python = Array.Find(venv, File.Exists);
            if (python != null) return true;
            if (!AllowSystemPython)
                return Fail(FolderName + " 尚未安裝 Python 環境：請先執行 " + (IsWindows ? "setup_windows.cmd" : "setup_mac.command"),
                            FolderName + " has no Python environment yet: run " + (IsWindows ? "setup_windows.cmd" : "setup_mac.command") + " first");
            // 系統的 Python 3：Windows 先用 py 啟動器 (-3)，再找 python.exe (略過 Microsoft Store 的捷徑)
            if (IsWindows)
            {
                python = OnPath("py.exe");
                if (python != null) pythonPrefix = "-3 ";
                else python = OnPath("python.exe");
            }
            else python = OnPath("python3");
            return python != null || Fail("找不到 Python 3：請安裝 Python 3.10 以上", "Python 3 not found: install Python 3.10 or newer");
        }

        static string OnPath(string name)
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                if (dir.Trim() == "" || dir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                try
                {
                    string f = Path.Combine(dir.Trim(), name);
                    if (File.Exists(f)) return f;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        string FindFolder()
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            if (!string.IsNullOrEmpty(FolderSetting))
            {
                string f = Path.IsPathRooted(FolderSetting) ? FolderSetting : Path.Combine(projectRoot, FolderSetting);
                return File.Exists(Path.Combine(f, ScriptName)) ? Path.GetFullPath(f) : null;
            }
            // 編輯器：Assets → BCI_Darts → 上層；執行檔：<名稱>_Data → 執行檔資料夾 → 上層…
            DirectoryInfo dir = new DirectoryInfo(Application.dataPath);
            for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
            {
                string f = Path.Combine(dir.FullName, FolderName);
                if (File.Exists(Path.Combine(f, ScriptName))) return f;
            }
            return null;
        }

        static string Why(string err, int code) { return err != "" ? err : L.T("結束代碼 ", "exit code ") + code; }

        /// <summary>zh 寫進紀錄檔；畫面上的說明依目前語言 (text 優先，否則 zh / en)。</summary>
        bool Fail(string message, string en, System.Func<string> text = null)
        {
            State = Phase.Failed;
            RestartScheduled = false;
            statusText = text ?? (() => L.T(message, en ?? message));
            Write("[game] " + message);
            Debug.LogWarning("[BciDarts] " + message);
            return false;
        }

        // ------------------------------------------------------------ 紀錄

        void OpenLog()
        {
            lock (logLock)
            {
                if (log != null) return;
                try
                {
                    string dir = Path.Combine(folder, "outputs");
                    Directory.CreateDirectory(dir);
                    log = new StreamWriter(Path.Combine(dir, LogName), false, new UTF8Encoding(false)) { AutoFlush = true };
                }
                catch (Exception e) { Debug.LogWarning("[BciDarts] 無法寫入 " + ScriptName + " 紀錄：" + e.Message); }
            }
        }

        void Write(string line)
        {
            lock (logLock)
            {
                if (log == null) return;
                try { log.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " " + line); } catch (Exception) { }
            }
        }

        /// <summary>背景執行緒：程式的一行輸出。錯誤訊息留下來，程式結束時顯示原因。</summary>
        void OnLine(string line, bool stderr)
        {
            if (line == null) return;
            Write((stderr ? "! " : "  ") + line);
            bool error = line.StartsWith("ERROR:") ||
                         (stderr && (line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0 || line.StartsWith("錯誤")));
            if (error) lastError = line.Length > 160 ? line.Substring(0, 160) + "…" : line;
        }

        static bool HasExited(Process p)
        {
            try { return p.HasExited; } catch (Exception) { return true; }
        }

        static int SafeExitCode(Process p)
        {
            try { return p.ExitCode; } catch (Exception) { return -1; }
        }

        protected static string Quote(string s) { return "\"" + s + "\""; }
    }
}
