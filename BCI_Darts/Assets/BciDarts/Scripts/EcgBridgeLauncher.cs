// 遊戲開啟時自動啟動 ecg_unity_bridge/run.py (ECG → R 波 → 心跳)，不必先另外執行 start_windows.bat。
//
//   python run.py --parent-pid <遊戲 PID> --port <port> [ecgExtraArgs]
//
// 訊號來源 (Arduino 序列埠 / AD3 / 模擬) 與序列埠依 ecg_unity_bridge/bridge_config.json；
// ecgExtraArgs 可覆寫，例如 "--source serial --serial-port auto" (自動找 USB 連接的 Arduino)。
// 程式每 0.5 秒送 "ecg <狀態> <來源>"；遊戲結束時送 "quit" 讓它釋放序列埠 / AD3，
// 它也會在遊戲行程消失時自行結束 (--parent-pid)。
//
// 只用 Python 標準函式庫 (序列埠模式另需 pyserial)：資料夾有 .venv 就用 .venv，否則用系統的 Python 3。
// 程式輸出寫在 ecg_unity_bridge/outputs/ecg_bridge_unity.log。
using UnityEngine;

namespace BciDarts
{
    public class EcgBridgeLauncher : BridgeLauncher
    {
        [Tooltip("ecg_unity_bridge 資料夾；留空 = 自動尋找 (專案或執行檔的上層資料夾)")]
        public string ecgFolder = "";
        [Tooltip("其他 run.py 參數，覆寫 bridge_config.json；例如 --source serial --serial-port auto")]
        public string extraArguments = "";

        protected override string DisplayName { get { return L.T("ECG 程式", "ECG program"); } }
        protected override string StartingText { get { return L.T("啟動 ECG 程式中…", "Starting ECG program…"); } }
        protected override string FolderName { get { return "ecg_unity_bridge"; } }
        protected override string FolderSetting { get { return ecgFolder; } }
        protected override string FolderSettingName { get { return "ecgFolder"; } }
        protected override string ScriptName { get { return "run.py"; } }
        protected override string LogName { get { return "ecg_bridge_unity.log"; } }
        protected override bool Connected { get { return hub.EcgConnected; } }
        protected override string RetryHint { get { return L.T("。檢查後按 9 重試", ". Check it, then press 9 to retry"); } }
        protected override bool AllowSystemPython { get { return true; } }

        protected override bool AskToQuit()
        {
            return udp.HasEcgSender && udp.SendToEcg("quit");
        }

        protected override string ScriptArguments(int udpPort, int gamePid)
        {
            string args = "--parent-pid " + gamePid + " --port " + udpPort;
            if (!string.IsNullOrEmpty(extraArguments)) args += " " + extraArguments.Trim();
            return args;
        }
    }
}
