// 生理訊號中樞：遊戲只從這裡讀取「視線、專注度、心跳、眨眼」四個通道。
// 任何訊號來源（鍵鼠模擬、UDP、未來直接寫的 SDK 橋接）都呼叫 Push...() 把資料送進來。
// 每個通道可獨立選擇要聽「模擬」還是「外部」來源，方便逐一整合真實訊號。
using UnityEngine;

namespace BciDarts
{
    public enum SignalSource { Simulated, External }

    public class BioSignalHub : MonoBehaviour
    {
        [Header("各通道目前採用的來源")]
        public SignalSource gazeSource = SignalSource.Simulated;
        public SignalSource focusSource = SignalSource.Simulated;
        public SignalSource heartSource = SignalSource.Simulated;
        public SignalSource blinkSource = SignalSource.Simulated;

        [Header("平滑")]
        [Tooltip("專注度平滑時間(秒)。分類器若只輸出 0/1，這個值會讓專注度條漸進變化。")]
        public float focusSmoothTime = 0.4f;
        [Tooltip("外部視線座標的平滑時間(秒)，用來壓低眼動儀雜訊；0 = 不平滑。")]
        public float externalGazeSmoothTime = 0.08f;

        [Header("EEG 狀態 (game_bridge.py 每 0.25 秒送一次)")]
        [Tooltip("超過這麼久(秒)沒收到 EEG 狀態就視為未連線")]
        public float eegTimeout = 2f;

        /// <summary>視線位置，Viewport 座標：(0,0)=畫面左下，(1,1)=右上。</summary>
        public Vector2 GazeViewport { get; private set; } = new Vector2(0.5f, 0.5f);
        /// <summary>專注度 0(放鬆)~1(專注)，已平滑。</summary>
        public float Focus { get; private set; } = 0.5f;
        /// <summary>目前心率 (BPM)。</summary>
        public float Bpm { get; private set; } = 70f;
        /// <summary>最近一次心跳 (R 波) 的 Time.time。</summary>
        public float LastBeatTime { get; private set; } = -999f;

        /// <summary>偵測到一次心跳。</summary>
        public event System.Action Beat;
        /// <summary>偵測到一次刻意眨眼。</summary>
        public event System.Action Blink;

        /// <summary>EEG 狀態：ok、uncertain、warming_up、calibrating、poor_signal、stale…；"" = 從未收到。</summary>
        public string EegStatus { get; private set; } = "";
        /// <summary>warming_up：視窗已收集的比例；calibrating：本階段錄製進度。0~1。</summary>
        public float EegProgress { get; private set; }
        /// <summary>calibrating 時為 "Relax" 或 "Focus"。</summary>
        public string EegCalibrationPhase { get; private set; } = "";
        /// <summary>calibrating 時的訊號狀態 (ok、poor_signal…)；searching 時為原因 (scanning、not_found、busy、lost)。</summary>
        public string EegSignal { get; private set; } = "";
        /// <summary>最近一次收到 EEG 狀態的 Time.time。</summary>
        public float LastEegTime { get; private set; } = -999f;
        /// <summary>Python 端正在送 EEG 狀態 (且尚未結束)。</summary>
        public bool EegConnected
        {
            get { return Time.time - LastEegTime < eegTimeout && EegStatus != "stopped"; }
        }
        /// <summary>最近一次完成 (或失敗) 的個人校正結果：ok、poor、failed；"" = 本次尚未校正。
        /// 取消的校正不會改變這個值 (Python 端沿用原本的校正)。</summary>
        public string EegCalibrationResult { get; private set; } = "";
        /// <summary>EEG 個人校正結束；參數 = ok、poor、failed 或 cancelled。</summary>
        public event System.Action<string> EegCalibrated;

        /// <summary>手部追蹤狀態 (hand_bridge.py 每 0.25 秒送一次)：tracking、no_hand、no_camera、stopped…；"" = 從未收到。</summary>
        public string HandStatus { get; private set; } = "";
        /// <summary>最近一次收到手部追蹤狀態的 Time.time。</summary>
        public float LastHandTime { get; private set; } = -999f;
        /// <summary>Python 手部追蹤程式正在送狀態 (且尚未結束)。</summary>
        public bool HandConnected
        {
            get { return Time.time - LastHandTime < eegTimeout && HandStatus != "stopped"; }
        }

        /// <summary>ECG 程式狀態 (ecg_unity_bridge 每 0.5 秒送一次)：warmup、waiting_for_beat、tracking、
        /// no_recent_beat、interference、data_gap…、stopped；"" = 從未收到。</summary>
        public string EcgStatus { get; private set; } = "";
        /// <summary>ECG 訊號來源：serial (Arduino)、ad3、simulate (模擬，不是真人訊號)。</summary>
        public string EcgSource { get; private set; } = "";
        /// <summary>最近一次收到 ECG 狀態的 Time.time。</summary>
        public float LastEcgTime { get; private set; } = -999f;
        /// <summary>Python ECG 程式正在送狀態 (且尚未結束)。</summary>
        public bool EcgConnected
        {
            get { return Time.time - LastEcgTime < eegTimeout && EcgStatus != "stopped"; }
        }

        Vector2 gazeTarget = new Vector2(0.5f, 0.5f);
        Vector2 gazeVel;
        float focusTarget = 0.5f;
        float focusVel;
        float explicitBpmTime = -999f;

        // ---------- 來源呼叫的入口 ----------

        public void PushGaze(SignalSource from, Vector2 viewport)
        {
            if (from != gazeSource) return;
            gazeTarget = new Vector2(Mathf.Clamp01(viewport.x), Mathf.Clamp01(viewport.y));
        }

        public void PushFocus(SignalSource from, float value01)
        {
            if (from != focusSource) return;
            focusTarget = Mathf.Clamp01(value01);
        }

        /// <summary>直接指定 BPM（若來源只送心跳事件可以不呼叫，Hub 會自己由間隔估算）。</summary>
        public void PushBpm(SignalSource from, float bpm)
        {
            if (from != heartSource) return;
            Bpm = Mathf.Clamp(bpm, 30f, 220f);
            explicitBpmTime = Time.time;
        }

        public void PushBeat(SignalSource from)
        {
            if (from != heartSource) return;
            float now = Time.time;
            float rr = now - LastBeatTime;
            LastBeatTime = now;
            // 近 5 秒沒有收到明確的 BPM，就用 R-R 間隔估算
            if (now - explicitBpmTime > 5f && rr > 0.27f && rr < 2f)
                Bpm = Mathf.Lerp(Bpm, 60f / rr, 0.35f);
            if (Beat != null) Beat.Invoke();
        }

        public void PushBlink(SignalSource from)
        {
            if (from != blinkSource) return;
            if (Blink != null) Blink.Invoke();
        }

        /// <summary>EEG 狀態只用來顯示，不受 focusSource 影響 (切到外部之前就能看到是否連上)。</summary>
        public void PushEegStatus(string status, float progress01, string phase, string signal)
        {
            EegStatus = status ?? "";
            EegProgress = Mathf.Clamp01(progress01);
            EegCalibrationPhase = phase ?? "";
            EegSignal = signal ?? "";
            LastEegTime = Time.time;
        }

        /// <summary>result：ok、poor (建議重新校正)、failed (校正未完成) 或 cancelled (玩家按 Esc 取消)。</summary>
        public void PushEegCalibrated(string result)
        {
            result = result ?? "";
            if (result != "cancelled") EegCalibrationResult = result;
            EegStatus = "calibrated";       // 立刻關閉校正畫面，不必等下一個狀態訊息
            LastEegTime = Time.time;
            if (EegCalibrated != null) EegCalibrated.Invoke(result);
        }

        /// <summary>手部追蹤狀態只用來顯示與自動切換瞄準來源。</summary>
        public void PushHandStatus(string status)
        {
            HandStatus = status ?? "";
            LastHandTime = Time.time;
        }

        /// <summary>ECG 狀態只用來顯示與自動切換心跳來源 (心跳本身是 beat 訊息)。</summary>
        public void PushEcgStatus(string status, string source)
        {
            EcgStatus = status ?? "";
            EcgSource = source ?? "";
            LastEcgTime = Time.time;
        }

        // ---------- 每幀平滑 ----------

        void Update()
        {
            float gs = gazeSource == SignalSource.External ? externalGazeSmoothTime : 0f;
            GazeViewport = gs > 0.001f
                ? Vector2.SmoothDamp(GazeViewport, gazeTarget, ref gazeVel, gs)
                : gazeTarget;

            Focus = focusSmoothTime > 0.001f
                ? Mathf.SmoothDamp(Focus, focusTarget, ref focusVel, focusSmoothTime)
                : focusTarget;
        }

        public static string SourceName(SignalSource s)
        {
            return s == SignalSource.Simulated ? L.T("模擬", "simulated") : L.T("外部", "external");
        }
    }
}
