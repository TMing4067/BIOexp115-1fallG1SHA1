// 遊戲開啟時自動啟動 hand_unity_bridge/hand_bridge.py (攝影機手部追蹤 → 瞄準)，
// 不必先另外執行 run_windows.cmd。
//
//   python hand_bridge.py --camera <handCamera> --parent-pid <遊戲 PID> --udp-port <port>
//                         [--no-preview] [--margin <handMargin>] [handExtraArgs]
//
// 遊戲結束時送 "quit" 讓它釋放攝影機；它也會在遊戲行程消失時自行結束 (--parent-pid)。
// 找不到攝影機時程式會結束，自動重試幾次後停止；之後按 7 切到外部瞄準時會再試一次。
//
// hand_unity_bridge 資料夾：handFolder (可留空)，否則從專案 / 執行檔往上層找。
// Python 使用 hand_unity_bridge/setup_windows.cmd 建立的 .venv (需要 mediapipe、opencv)。
// 程式輸出寫在 hand_unity_bridge/outputs/hand_bridge_unity.log。
using System.Globalization;
using UnityEngine;

namespace BciDarts
{
    public class HandBridgeLauncher : BridgeLauncher
    {
        [Tooltip("hand_unity_bridge 資料夾；留空 = 自動尋找 (專案或執行檔的上層資料夾)")]
        public string handFolder = "";
        [Tooltip("攝影機編號 (0 = 預設攝影機)")]
        public int cameraIndex = 0;
        [Tooltip("顯示攝影機預覽視窗 (手部骨架與瞄準點，螢幕左下角)")]
        public bool showPreview = true;   // 改：預設開啟 (原本 false)
        [Tooltip("另開「鏡頭畫面」視窗：只有攝影機拍到的畫面 (沒有字與手部骨架)，在預覽視窗右邊")]
        public bool showCameraView = true;
        [Tooltip("邊緣留白比例 (0～0.44)：手不用伸到畫面角落就能瞄完整個鏢靶")]
        public float margin = 0f;
        [Tooltip("其他 hand_bridge.py 參數，例如 --min-confidence 0.6")]
        public string extraArguments = "";

        protected override string DisplayName { get { return L.T("手部追蹤程式", "hand-tracking program"); } }
        protected override string FolderName { get { return "hand_unity_bridge"; } }
        protected override string FolderSetting { get { return handFolder; } }
        protected override string FolderSettingName { get { return "handFolder"; } }
        protected override string ScriptName { get { return "hand_bridge.py"; } }
        protected override string LogName { get { return "hand_bridge_unity.log"; } }
        protected override bool Connected { get { return hub.HandConnected; } }
        protected override string RetryHint { get { return L.T("。檢查後按 7 重試", ". Check it, then press 7 to retry"); } }

        protected override bool AskToQuit()
        {
            return udp.HasHandSender && udp.SendToHand("quit");
        }

        protected override string ScriptArguments(int udpPort, int gamePid)
        {
            string args = "--camera " + cameraIndex + " --parent-pid " + gamePid + " --udp-port " + udpPort;
            if (!showPreview) args += " --no-preview";
            if (showCameraView) args += " --camera-view";
            if (margin > 0f) args += " --margin " + margin.ToString("0.###", CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(extraArguments)) args += " " + extraArguments.Trim();
            return args;
        }
    }
}
