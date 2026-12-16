// 遊戲開啟時自動啟動 brainlink_focus/game_bridge.py (BrainLink 頭戴 → 專注度 → UDP)，
// 不必先另外執行 run_windows.cmd。
//
//   python game_bridge.py --port auto --wait-for-headset --parent-pid <遊戲 PID>
//                         --udp-port <port> --calibration players/<eegPlayerFile>.json
//
// --port auto：自動找出頭戴的藍牙序列埠；--wait-for-headset：頭戴還沒開機、被其他程式占用
// (例如 115-1_brainlink.exe) 或中途斷線時持續重新尋找 (遊戲顯示 eeg searching <原因>)。
// 遊戲結束時送 "quit" 讓它正常收尾；它也會在遊戲行程消失時自行結束 (--parent-pid)。
//
// brainlink_focus 資料夾：brainlinkFolder (可留空)，否則從專案 / 執行檔往上層找
// 含有 brainlink_focus/game_bridge.py 的資料夾。Python 使用 setup_windows.cmd 建立的 .venv。
// 程式輸出寫在 brainlink_focus/outputs/game_bridge_unity.log。
// 啟動、重新啟動與結束的共同邏輯在 BridgeLauncher。
using System.IO;
using UnityEngine;

namespace BciDarts
{
    public class EegBridgeLauncher : BridgeLauncher
    {
        [Tooltip("brainlink_focus 資料夾；留空 = 自動尋找 (專案或執行檔的上層資料夾)")]
        public string brainlinkFolder = "";
        [Tooltip("個人校正檔 players/<名稱>.json：主選單按 E 校正後寫入，下次開遊戲沿用")]
        public string playerFile = "game";

        protected override string DisplayName { get { return L.T("EEG 程式", "EEG program"); } }
        protected override string StartingText { get { return L.T("啟動 EEG 程式中…", "Starting EEG program…"); } }
        protected override string FolderName { get { return "brainlink_focus"; } }
        protected override string FolderSetting { get { return brainlinkFolder; } }
        protected override string FolderSettingName { get { return "brainlinkFolder"; } }
        protected override string ScriptName { get { return "game_bridge.py"; } }
        protected override string LogName { get { return "game_bridge_unity.log"; } }
        protected override bool Connected { get { return hub.EegConnected; } }
        protected override string RetryHint { get { return L.T("。檢查後在主選單按 E 重試", ". Check it, then choose EEG calibration on the menu to retry"); } }

        protected override bool AskToQuit()
        {
            return udp.HasEegSender && udp.SendToEeg("quit");
        }

        protected override string ScriptArguments(int udpPort, int gamePid)
        {
            return "--port auto --wait-for-headset" +
                   " --parent-pid " + gamePid +
                   " --udp-port " + udpPort +
                   " --calibration " + Quote(Path.Combine("players", playerFile + ".json"));
        }
    }
}
