// 遊戲主程式：01 規則 (301/501/701) 與 Cricket (規則在 Cricket.cs)、回合流程、電腦對手、鏡頭運動，
// 以及「視線 + 專注晃動 + 心跳抖動 → 準心位置」的計算。
//
// 使用方式：把整個 BciDarts 資料夾放進 Unity 專案的 Assets 後直接按 Play 即可，
// 不需要手動在場景裡放任何物件 (本腳本會自動建立)。
// 若想在 Inspector 調參數並保存，可在場景建立一個空物件並掛上 DartsGame。
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace BciDarts
{
    /// <summary>對應提案中依序達成的三種模式。</summary>
    public enum ControlMode { GazeOnly, GazeEeg, GazeEegEcg }

    public partial class DartsGame : MonoBehaviour   // partial：改版流程在 DartsGameFlow.cs
    {
        public static DartsGame Instance;

        [Header("規則")]
        public int startScore = 501;
        public bool doubleOut = false;
        public bool cpuOpponent = true;
        public int maxRounds = 15;

        [Header("Cricket (主選單 [4])")]
        [Tooltip("Cricket 模式：20～15 與紅心各打 3 個標記封閉，規則見 Cricket.cs")]
        public bool cricket = false;
        [Tooltip("Cricket 的回合數 (Novice / Hard，以及沒有電腦對手的練習)")]
        public int cricketRounds = 15;
        [Tooltip("Cricket 的回合數 (Pro)")]
        public int cricketRoundsPro = 10;
        [Tooltip("對電腦時的開局分數 (讓分)：正 = 玩家先得、負 = 電腦先得、0 = 不讓分。Novice")]
        public int cricketHandicapNovice = 0;
        [Tooltip("對電腦時的開局分數 (讓分)：Hard。負數 = 電腦開局先得分 (例如 -50)")]
        public int cricketHandicapHard = 0;
        [Tooltip("對電腦時的開局分數 (讓分)：Pro")]
        public int cricketHandicapPro = 60;
        [Tooltip("只有玩家封閉的區域 (像 DARTSLIVE 一樣整塊亮燈)")]
        public Color cricketPlayerColor = new Color(0.1f, 0.36f, 1f);
        [Tooltip("只有電腦封閉的區域")]
        public Color cricketCpuColor = new Color(0.92f, 0.12f, 0.1f);
        [Tooltip("還需要打的目標 (倍數區用這個顏色，單倍區較淡)")]
        public Color cricketTargetColor = new Color(1f, 0.86f, 0.08f);
        [Tooltip("非目標的數字 (1～14) 與雙方都封閉的目標 (淺色單倍區；深色單倍區與倍數區較暗)")]
        public Color cricketGreyColor = new Color(0.36f, 0.36f, 0.38f);

        [Header("控制模式")]
        public ControlMode mode = ControlMode.GazeEegEcg;

        [Header("專注度 → 落點範圍 (飛鏢以高斯分布落在圈內，類似 FF7 Remake 的射飛鏢，沒有倒數計時)")]
        [Tooltip("完全專注時的目標區半徑 (靶面單位，靶半徑 = 1；內紅心半徑 0.065)")]
        public float zoneMinRadius = 0.05f;
        [Tooltip("完全不專注時的目標區半徑")]
        public float zoneMaxRadius = 0.40f;
        [Tooltip("半徑 = 最小 + (最大 - 最小) × (1 - 專注度) ^ 此指數")]
        public float zoneFocusExponent = 1f;
        [Tooltip("僅視線模式 (不使用 EEG) 時的固定半徑")]
        public float zoneRadiusNoEeg = 0.2f;
        [Tooltip("落點標準差 = 半徑 × 此值 (落點以高斯分布集中在圈心，超出圈外的重抽)。0.5：約 86% 本來就落在圈內")]
        public float landingSigma = 0.5f;
        [Tooltip("遊戲使用的專注度 = 原始專注度 ^ 此值 (1 = 不調整)。>1 時需要更高的原始專注度才接近 100%：1.4 時原始 0.9 → 86%、0.95 → 93%、1.0 → 100%")]
        public float focusCurveExponent = 1.4f;

        [Header("專注度 → 瞄準點漂移 (在小圓內隨機漂移，不規則)")]
        [Tooltip("完全不專注時，瞄準點離視線位置的最大漂移距離 (靶面單位)")]
        public float driftRadius = 0.08f;
        [Tooltip("隨機漂移的速度")]
        public float driftSpeed = 0.4f;
        [Tooltip("漂移量 = (1 - 專注度) ^ 此指數。預設 2：專注度 0.9 只剩 1%、0.5 剩 25%")]
        public float driftFocusExponent = 2f;

        [Header("心跳 → 準心沿徑向抖動 (藍色箭頭)")]
        [Tooltip("BPM 不超過 heartBpmPivot 時每次心跳的抖動幅度 (靶面單位，靶半徑 = 1)。0.105 = 原本 80 BPM 時的幅度")]
        public float heartAmplitude = 0.105f;
        [Tooltip("抖動衰減時間 (秒)")]
        public float heartDecay = 0.14f;
        [Tooltip("抖動振盪頻率 (Hz)")]
        public float heartOscillation = 5f;
        [Tooltip("BPM 超過此值後抖動開始指數增加")]
        public float heartBpmPivot = 80f;
        [Tooltip("幅度 = heartAmplitude × 此值 ^ (BPM − heartBpmPivot)。1.15：85 BPM 約 2 倍、90 BPM 約 4 倍、95 BPM 約 8 倍")]
        public float heartBpmGrowth = 1.15f;
        [Tooltip("幅度上限 (靶面單位，乘上難度倍率之前)：心跳很快時準心不會整個飛出鏢靶")]
        public float heartMaxAmplitude = 0.6f;
        [Tooltip("難度 [B] 對心跳抖動的倍率：Novice")]
        public float heartScaleNovice = 1f;
        [Tooltip("難度 [B] 對心跳抖動的倍率：Hard")]
        public float heartScaleHard = 1.2f;
        [Tooltip("難度 [B] 對心跳抖動的倍率：Pro")]
        public float heartScalePro = 1.5f;

        [Header("發射")]
        [Tooltip("眨眼冷卻時間 (秒)，避免重複觸發")]
        public float blinkCooldown = 1.0f;
        public float flightTime = 0.38f;

        [Header("電腦對手")]
        [Tooltip("難度 (主選單 [B] 切換)：電腦 Novice = 原本的電腦；Hard ≈ DARTSLIVE Rt17；Pro ≈ PDC 世界前 50。也決定玩家心跳抖動的倍率 (heartScale…)")]
        public CpuLevel cpuLevel = CpuLevel.Novice;
        [Tooltip("Novice 電腦落點的標準差 (靶面單位)，越大越不準")]
        public float cpuSpread = 0.15f;
        [Tooltip("Hard 電腦落點的標準差 (靶面單位)。0.076 ≈ DARTSLIVE Rt17 (0.087 ≈ Rt15、0.106 ≈ Rt12)，校正方式見 CpuBot.cs")]
        public float cpuHardSpread = CpuBot.HardSigma;
        [Tooltip("Pro 電腦落點的標準差 (靶面單位)。0.039 ≈ 鋼鏢三鏢平均 93 (PDC 世界前 50)")]
        public float cpuProSpread = CpuBot.ProSigma;

        [Header("EEG (BrainLink) 自動連線")]
        [Tooltip("遊戲開啟時自動啟動 brainlink_focus/game_bridge.py 並尋找頭戴 (不必先執行 run_windows.cmd)")]
        public bool autoStartEeg = true;
        [Tooltip("brainlink_focus 資料夾；留空 = 自動尋找 (BCI_Darts 或執行檔的上層資料夾)")]
        public string brainlinkFolder = "";
        [Tooltip("個人校正檔 brainlink_focus/players/<名稱>.json (主選單按 E 校正後寫入，下次沿用)")]
        public string eegPlayerFile = "game";
        [Tooltip("校正第 3 段 (刻意眨眼) 要求的次數：須與 game_bridge.py --blink-count 相同 (預設 5)")]
        public int blinkCalCount = 5;

        [Header("手部追蹤 (攝影機) 自動啟動")]
        [Tooltip("遊戲開啟時自動啟動 hand_unity_bridge/hand_bridge.py (不必先執行 run_windows.cmd)")]
        public bool autoStartHand = true;
        [Tooltip("hand_unity_bridge 資料夾；留空 = 自動尋找 (BCI_Darts 或執行檔的上層資料夾)")]
        public string handFolder = "";
        [Tooltip("攝影機編號 (0 = 預設攝影機)")]
        public int handCamera = 0;
        [Tooltip("顯示攝影機預覽視窗 (手部骨架與瞄準點，螢幕左下角；ECG 波形在右下)。按視窗的 X 只關預覽，追蹤繼續")]
        public bool handPreview = true;   // 改：預設開啟 (原本 false)
        [Tooltip("另開「鏡頭畫面」視窗：只有攝影機拍到的畫面 (沒有字與手部骨架)，在預覽視窗右邊。按 X 只關這個視窗")]
        public bool handCameraView = true;
        [Tooltip("邊緣留白比例 0～0.44：手不用伸到畫面角落就能瞄完整個鏢靶")]
        public float handMargin = 0f;

        [Header("ECG 自動啟動")]
        [Tooltip("遊戲開啟時自動啟動 ecg_unity_bridge/run.py (不必先執行 start_windows.bat)；訊號來源依 bridge_config.json")]
        public bool autoStartEcg = true;
        [Tooltip("ecg_unity_bridge 資料夾；留空 = 自動尋找 (BCI_Darts 或執行檔的上層資料夾)")]
        public string ecgFolder = "";
        [Tooltip("其他 run.py 參數，覆寫 bridge_config.json；例如 --source serial --serial-port auto")]
        public string ecgArguments = "";

        [Header("結束提示 (像飛鏢機台)")]
        [Tooltip("剩餘分數可以一鏢歸零時，讓能直接結束的分區亮黃燈 (雙倍出時只有雙倍區與內紅心)")]
        public bool showCheckout = true;
        [Tooltip("結束區的顏色")]
        public Color checkoutColor = new Color(1f, 0.93f, 0.08f);   // 改：亮黃色 (原本 1, 0.78, 0.12)
        [Tooltip("結束區閃爍 (改版預設關閉：恆亮，不閃爍)")]
        public bool checkoutBlink = false;
        [Tooltip("結束區每秒閃爍次數 (checkoutBlink 開啟時)")]
        public float checkoutBlinkHz = 2f;

        [Header("其他")]
        public bool heartbeatSound = true;
        public int udpPort = 5005;
        [Tooltip("啟動時開啟 4x 反鋸齒 (MSAA)，讓 3D 邊緣較平滑")]
        public bool antiAliasing = true;

        enum State { Menu, PlayerAim, Flying, CpuTurn, Between, Result }
        State state = State.Menu;

        BioSignalHub hub;
        KeyboardMouseSimulator sim;
        UdpSignalReceiver udp;
        EegBridgeLauncher eegLauncher;      // autoStartEeg 關閉時為 null
        HandBridgeLauncher handLauncher;    // autoStartHand 關閉時為 null
        EcgBridgeLauncher ecgLauncher;      // autoStartEcg 關閉時為 null
        bool eegFocusSwitched;              // EEG 第一次連上時已把專注度切到外部
        bool handAimSwitched;               // 手部追蹤第一次連上時已把瞄準切到外部
        bool ecgHeartSwitched;              // ECG 第一次追蹤到真實心跳時已把心跳切到外部
        string prevEegStatus = "";          // 用來偵測 eeg blink_ok|blink_poor|blink_failed 剛到
        string blinkCalResult = "";         // 本次眨眼校正結果：ok / poor / failed；"" = 尚未校正
        int blinkCueShown;                  // Blink 校正階段已顯示幾次「眨！」
        SceneRefs scene;
        Hud hud;
        Sfx sfx;
        MusicPlayer music;
        LightShow lightShow;
        float shake;

        CpuBot cpuBot;          // Hard / Pro；Novice 時為 null (用 CpuAim)
        CricketBot cricketBot;  // Cricket 對電腦時
        CricketState cricketState;  // Cricket 進行中 (01 時為 null)
        Material[][] cricketMats;   // BuildCricketMats()
        int cricketLook = -1;       // 鏢靶與機台目前的外觀：1 = Cricket、0 = 01、-1 = 未設定
        int roundsThisGame;
        int turnMarks;              // Cricket 本回合有效標記
        Vector2 thrown;             // ThrowDart() 的落點
        bool turnOver;              // 計分後本回合立刻結束 (爆鏢 / 獲勝)
        float turnOverWait;
        readonly System.Random cpuRng = new System.Random();
        readonly int[] remaining = new int[2];
        int activePlayer, round, winner;
        readonly List<Dart> darts = new List<Dart>();

        Vector2 rawAim, aimPoint;
        Material checkoutMat;
        readonly List<int> checkoutIds = new List<int>();   // 目前亮著的結束區
        bool keepCheckout;   // 改版：慢動作飛行中結束區保持亮著 (落地才知道有沒有贏)
        int checkoutKey = -1;                               // 剩餘分數 × 2 + 雙倍出；-1 = 不顯示
        bool blinkRequested;
        float aimStartTime, cooldownUntil;

        static readonly Vector3 AimCamPos = new Vector3(0f, 0f, -6.2f);
        static readonly Vector3 CpuCamPos = new Vector3(3.6f, 0.5f, -4.6f);
        Vector3 camPos, camLook, camPosTarget, camLookTarget, camPosVel, camLookVel;

        /// <summary>目標區中心 (加上漂移與心跳抖動後的瞄準點，靶面單位)。</summary>
        public Vector2 ZoneCenter { get { return aimPoint; } }
        /// <summary>目標區半徑 (靶面單位)：飛鏢會隨機落在以 ZoneCenter 為圓心的這個圓內。</summary>
        public float ZoneRadius { get; private set; }
        /// <summary>玩家最近一次飛鏢的落點。</summary>
        public Vector2 LastThrowTarget { get; private set; }

        bool SwayOn { get { return mode != ControlMode.GazeOnly; } }
        bool HeartOn { get { return mode == ControlMode.GazeEegEcg; } }

        // ------------------------------------------------------------ 初始化

        void Awake() { Instance = this; }

        void Start()
        {
            Application.targetFrameRate = 60;
            // 執行 game_bridge.py 的終端機在前景時，遊戲仍要更新 (校正畫面、專注度)
            Application.runInBackground = true;
            if (antiAliasing) ApplyAntiAliasing();
            Font font = LoadFont();

            hub = GetComponent<BioSignalHub>();
            if (hub == null) hub = gameObject.AddComponent<BioSignalHub>();
            sim = GetComponent<KeyboardMouseSimulator>();
            if (sim == null) sim = gameObject.AddComponent<KeyboardMouseSimulator>();
            sim.hub = hub;
            udp = GetComponent<UdpSignalReceiver>();
            if (udp == null)
            {
                // 先停用再加元件，才能在 OnEnable 開埠之前設定好 port
                GameObject ugo = new GameObject("UDP Receiver");
                ugo.SetActive(false);
                ugo.transform.SetParent(transform, false);
                udp = ugo.AddComponent<UdpSignalReceiver>();
                udp.port = udpPort;
                udp.hub = hub;
                ugo.SetActive(true);
            }
            else udp.hub = hub;

            if (autoStartEeg)
            {
                eegLauncher = gameObject.AddComponent<EegBridgeLauncher>();
                eegLauncher.hub = hub;
                eegLauncher.udp = udp;
                eegLauncher.brainlinkFolder = brainlinkFolder;
                eegLauncher.playerFile = eegPlayerFile;
            }
            if (autoStartHand)
            {
                handLauncher = gameObject.AddComponent<HandBridgeLauncher>();
                handLauncher.hub = hub;
                handLauncher.udp = udp;
                handLauncher.handFolder = handFolder;
                handLauncher.cameraIndex = handCamera;
                handLauncher.showPreview = handPreview;
                handLauncher.showCameraView = handCameraView;
                handLauncher.margin = handMargin;
            }
            if (autoStartEcg)
            {
                ecgLauncher = gameObject.AddComponent<EcgBridgeLauncher>();
                ecgLauncher.hub = hub;
                ecgLauncher.udp = udp;
                ecgLauncher.ecgFolder = ecgFolder;
                ecgLauncher.extraArguments = ecgArguments;
                // 比 EEG (1.5 秒) 早啟動：EEG 程式尋找頭戴時會逐一試開序列埠，先讓 ECG 拿到 Arduino 的埠
                ecgLauncher.existingBridgeWait = 0.7f;
            }

            scene = SceneBuilder.Build(transform, font);
            hud = new GameObject("HUD").AddComponent<Hud>();
            hud.transform.SetParent(transform, false);
            hud.Build(font);
            sfx = gameObject.AddComponent<Sfx>();
            music = GetComponent<MusicPlayer>();
            if (music == null) music = gameObject.AddComponent<MusicPlayer>();
            lightShow = gameObject.AddComponent<LightShow>();
            lightShow.Init(scene);
            InitRevamp(font);   // 改版：黑板選單、指標 + 眨眼、氛圍、慢動作、報告 (DartsGameFlow.cs)

            hub.Blink += OnBlink;
            hub.Beat += OnBeat;
            hub.EegCalibrated += OnEegCalibrated;

            camPos = camPosTarget = AimCamPos;
            camLook = camLookTarget = Vector3.zero;
            ApplyCamera();

            StartCoroutine(GameLoop());
        }

        void OnDestroy()
        {
            if (hub != null) { hub.Blink -= OnBlink; hub.Beat -= OnBeat; hub.EegCalibrated -= OnEegCalibrated; }
            if (Instance == this) Instance = null;
        }

        /// <summary>開啟 MSAA。URP 的設定存在管線資產上，用反射設定以免在非 URP 專案編譯失敗。</summary>
        static void ApplyAntiAliasing()
        {
            QualitySettings.antiAliasing = 4;
            try
            {
                UnityEngine.Rendering.RenderPipelineAsset rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
                if (rp == null) return;
                System.Reflection.PropertyInfo msaa = rp.GetType().GetProperty("msaaSampleCount");
                if (msaa != null && msaa.CanWrite) msaa.SetValue(rp, 4, null);
                System.Reflection.PropertyInfo scale = rp.GetType().GetProperty("renderScale");
                if (scale != null && scale.CanWrite && scale.CanRead && (float)scale.GetValue(rp, null) < 1f)
                    scale.SetValue(rp, 1f, null);
            }
            catch (System.Exception) { }
        }

        static Font LoadFont()
        {
            Font f = null;
            try
            {
                f = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft JhengHei", "PingFang TC", "Heiti TC", "Noto Sans CJK TC", "Arial" }, 32);
            }
            catch (System.Exception) { }
            if (f == null) { try { f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch (System.Exception) { } }
            if (f == null) { try { f = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch (System.Exception) { } }
            return f;
        }

        // ------------------------------------------------------------ 訊號事件

        void OnBlink()
        {
            // 改版：眨眼先交給指標 (選單、報告、選單按鈕待確認)；處理掉了就不射鏢。慢動作與轉場中不接受眨眼
            if (pointer != null && pointer.HandleBlink()) return;
            if (inTransition || (slowMotion != null && slowMotion.Active)) return;
            if (state == State.PlayerAim && OffBoard) return;   // 改版：指標在鏢靶外 (顯示手) 時不射鏢
            if (state == State.PlayerAim && Time.time >= cooldownUntil) blinkRequested = true;
        }

        void OnBeat()
        {
            hud.Pulse();
            if (recorder != null) recorder.Beat();
            bool inMatch = HeartOn && state != State.Menu && state != State.Result;
            // 改版：心跳聲音量與畫面脈動隨 BPM 增加 (60 BPM = 1 倍、120 BPM = 2 倍，有上限)
            float scale = atmosphere != null ? atmosphere.BpmScale(hub.Bpm) : 1f;
            if (heartbeatSound && inMatch) sfx.Heart(scale);
            if (atmosphere != null && inMatch && matchRunning) atmosphere.Beat(hub.Bpm);
        }

        void OnEegCalibrated(string result)
        {
            if (result == "ok") hud.Notice(L.T("EEG 校正完成", "EEG calibration complete"), new Color(0.45f, 1f, 0.6f), 2f);
            else if (result == "cancelled") hud.Notice(L.T("已取消校正，沿用原本的校正", "Calibration cancelled, keeping the previous one"), new Color(0.45f, 0.82f, 1f), 2.5f);
            else if (result == "failed")
                hud.Notice(L.T("校正失敗，請檢查頭戴後重新校正", "Calibration failed: check the headset and calibrate again"), new Color(1f, 0.45f, 0.35f), 4f);
            else hud.Notice(L.T("校正不佳，請重新校正", "Calibration was poor, please calibrate again"), new Color(1f, 0.45f, 0.35f), 3f);
        }

        // ------------------------------------------------------------ 每幀更新

        void Update()
        {
            if (scene == null) return;
            AutoSwitchFocusToEeg();
            AutoSwitchAimToHand();
            AutoSwitchHeartToEcg();
            HandleGlobalKeys();
            UpdateAim();
            UpdateCheckout();
            UpdateHud();
            UpdateRevamp();   // 改版：指標模式、選單按鈕、氛圍、記錄
            UpdateCamera();
        }

        /// <summary>EEG 程式第一次連上頭戴 (不再是 searching) 時，專注度與眨眼改用外部 UDP；之後仍可按 8 / 0 切回模擬。</summary>
        void AutoSwitchFocusToEeg()
        {
            if (eegFocusSwitched || !hub.EegConnected || hub.EegStatus == "searching") return;
            eegFocusSwitched = true;
            bool changed = hub.focusSource != SignalSource.External || hub.blinkSource != SignalSource.External;
            hub.focusSource = SignalSource.External;
            hub.blinkSource = SignalSource.External;
            if (changed)
                hud.Notice(L.T("已連上 BrainLink，專注度與眨眼改用頭戴（[8]/[0] 切換）", "BrainLink connected: focus and blinks now come from the headset ([8]/[0] to switch)"), new Color(0.45f, 1f, 0.6f), 3f);
        }

        /// <summary>手部追蹤程式第一次連上時，瞄準來源改用外部 UDP；之後仍可按 7 切回滑鼠。</summary>
        void AutoSwitchAimToHand()
        {
            if (handAimSwitched || !hub.HandConnected) return;
            if (hub.HandStatus != "tracking" && hub.HandStatus != "no_hand") return;
            handAimSwitched = true;
            if (hub.gazeSource == SignalSource.External) return;
            hub.gazeSource = SignalSource.External;
            hud.Notice(L.T("已連上手部追蹤，瞄準改用攝影機（[7] 切換）", "Hand tracking connected: aiming now uses the camera ([7] to switch)"), new Color(0.45f, 1f, 0.6f), 3f);
        }

        /// <summary>ECG 程式第一次追蹤到真實心跳時，心跳改用外部 UDP；模擬訊號 (simulate) 不切換。之後仍可按 9 切回模擬。</summary>
        void AutoSwitchHeartToEcg()
        {
            if (ecgHeartSwitched || !hub.EcgConnected || hub.EcgStatus != "tracking" || hub.EcgSource == "simulate") return;
            ecgHeartSwitched = true;
            if (hub.heartSource == SignalSource.External) return;
            hub.heartSource = SignalSource.External;
            hud.Notice(L.T("已連上 ECG，心跳改用心電訊號（[9] 切換）", "ECG connected: heartbeat now comes from the ECG ([9] to switch)"), new Color(0.45f, 1f, 0.6f), 3f);
        }

        /// <summary>按 7 / 9 切到外部時，若對應的程式已放棄自動重新啟動，顯示原因並重試。</summary>
        void RetryBridgeIfFailed(BridgeLauncher launcher, SignalSource now)
        {
            if (launcher == null || now != SignalSource.External || launcher.State != BridgeLauncher.Phase.Failed) return;
            string why = launcher.Status;
            if (launcher.Retry()) hud.Notice(L.T("重新啟動中…（上次：", "Restarting… (last time: ") + why + L.T("）", ")"), new Color(0.45f, 0.82f, 1f), 4f);
            else hud.Notice(launcher.Status, new Color(1f, 0.45f, 0.35f), 5f);
        }

        void HandleGlobalKeys()
        {
            if (InputCompat.KeyDown(KeyCode.M)) mode = (ControlMode)(((int)mode + 1) % 3);
            if (InputCompat.KeyDown(KeyCode.H)) hud.ToggleInfo();
            if (InputCompat.KeyDown(KeyCode.Alpha7))
            {
                hub.gazeSource = Flip(hub.gazeSource);
                RetryBridgeIfFailed(handLauncher, hub.gazeSource);
            }
            if (InputCompat.KeyDown(KeyCode.Alpha8)) hub.focusSource = Flip(hub.focusSource);
            if (InputCompat.KeyDown(KeyCode.Alpha9))
            {
                hub.heartSource = Flip(hub.heartSource);
                RetryBridgeIfFailed(ecgLauncher, hub.heartSource);
            }
            if (InputCompat.KeyDown(KeyCode.Alpha0)) hub.blinkSource = Flip(hub.blinkSource);

            // 校正中 (校正橫條顯示時) Esc = 取消校正，不回主選單
            bool esc = InputCompat.KeyDown(KeyCode.Escape);
            if (esc && EegCalibrating)
            {
                esc = false;
                CancelCalibration();
            }

            // 改版：回選單一律經過 AbortToMenu (還原慢動作、轉回黑板)
            if (state != State.Menu && (InputCompat.KeyDown(KeyCode.R) || esc)) AbortToMenu();
        }

        static SignalSource Flip(SignalSource s)
        {
            return s == SignalSource.Simulated ? SignalSource.External : SignalSource.Simulated;
        }

        /// <summary>
        /// 目標區中心 = 視線落點 + 專注不足造成的小幅隨機漂移 + 心跳造成的徑向抖動；
        /// 目標區半徑由專注度決定，眨眼時飛鏢以高斯分布落在圈內 (SampleLanding)。
        /// 之後要調整手感，改這個函式與上方的參數即可。
        /// </summary>
        void UpdateAim()
        {
            // 1) 視線 (Viewport) → 靶面座標：從攝影機射出一條線，求與 z = 0 靶面的交點
            Vector2 vp = GameReach(hub.GazeViewport);   // 改版：手部追蹤時鏢靶外放大 (鏢靶上 1:1)，見 DartsGameFlow.cs
            Ray ray = scene.cam.ViewportPointToRay(new Vector3(vp.x, vp.y, 0f));
            if (Mathf.Abs(ray.direction.z) > 1e-5f)
            {
                float t = -ray.origin.z / ray.direction.z;
                Vector3 p3 = ray.origin + ray.direction * t;
                OffBoard = new Vector2(p3.x, p3.y).magnitude > offBoardRadius;   // 改版：離開鏢靶 → 準心換成手
                rawAim = Vector2.ClampMagnitude(new Vector2(p3.x, p3.y), 1.6f);
            }
            float r = rawAim.magnitude;
            Vector2 p = rawAim;

            // 2) 專注度：越不專注，瞄準點在小圓內隨機漂移得越大 (半徑 driftRadius × 漂移量)。
            //    漂移量 = (1 - 專注度) ^ driftFocusExponent，非常專注時幾乎不動。
            float focus = GameFocus();
            if (SwayOn)
            {
                float unfocus = Mathf.Pow(1f - focus, Mathf.Max(0.1f, driftFocusExponent));
                p += RandomDrift(Time.time * driftSpeed) * (driftRadius * unfocus);
            }

            // 目標區半徑：越專注圈越小 (僅視線模式用固定半徑)
            ZoneRadius = SwayOn
                ? Mathf.Lerp(zoneMinRadius, zoneMaxRadius, Mathf.Pow(1f - focus, Mathf.Max(0.1f, zoneFocusExponent)))
                : zoneRadiusNoEeg;

            // 3) 心跳：每次 R 波讓準心沿徑向做一次衰減振盪，BPM 越高幅度越大 (HeartAmplitude)
            if (HeartOn)
            {
                float tb = Time.time - hub.LastBeatTime;
                float h = HeartAmplitude(hub.Bpm) * Mathf.Exp(-tb / Mathf.Max(0.01f, heartDecay)) *
                          Mathf.Sin(2f * Mathf.PI * heartOscillation * tb);
                Vector2 dir = r > 0.08f ? rawAim / r : new Vector2(0.7071f, 0.7071f);
                p += dir * h;
            }

            aimPoint = p;

            // 改版：「選單」按鈕待確認時準心換成手 (此時眨眼是回選單)
            bool show = state == State.PlayerAim && !MenuPending && !inTransition && !OffBoard;
            scene.crosshair.gameObject.SetActive(show);
            scene.gazeDot.gameObject.SetActive(show);
            scene.crosshair.position = new Vector3(aimPoint.x, aimPoint.y, -0.03f);
            scene.gazeDot.position = new Vector3(rawAim.x, rawAim.y, -0.025f);
            if (show)
            {
                // 外圈顏色與右側專注度條一致：橘 (不專注) → 淡青 (專注)；僅視線模式固定為淡青
                Color c = SwayOn
                    ? Color.Lerp(new Color(1f, 0.55f, 0.15f), new Color(0.85f, 0.97f, 1f), focus)
                    : new Color(0.85f, 0.97f, 1f);
                SceneBuilder.SetZone(scene, ZoneRadius, c, landingSigma);
            }
        }

        /// <summary>
        /// 平滑但不規則的 2D 隨機漂移，長度不超過 1。每個軸用兩層不同頻率、不同位置的 Perlin 雜訊相加，
        /// 兩軸互相獨立，所以軌跡不會沿固定曲線週期性來回。
        /// </summary>
        static Vector2 RandomDrift(float t)
        {
            float x = (Mathf.PerlinNoise(t, 0.37f) - 0.5f) + 0.5f * (Mathf.PerlinNoise(t * 2.7f + 41.3f, 11.3f) - 0.5f);
            float y = (Mathf.PerlinNoise(5.1f, t + 17.9f) - 0.5f) + 0.5f * (Mathf.PerlinNoise(23.7f, t * 2.7f + 63.1f) - 0.5f);
            return Vector2.ClampMagnitude(new Vector2(x, y) * 2f, 1f);
        }

        /// <summary>
        /// 落點：以 center 為中心、標準差 radius × sigmaFraction 的 2D 高斯分布，
        /// 截斷在半徑 radius 的圓內 (超出的重抽)。越專注 radius 越小，標準差也跟著變小。
        /// </summary>
        public static Vector2 SampleLanding(Vector2 center, float radius, float sigmaFraction)
        {
            if (radius <= 0f) return center;
            float sigma = radius * Mathf.Max(0.01f, sigmaFraction);
            for (int i = 0; i < 64; i++)
            {
                Vector2 o = new Vector2(Gauss(), Gauss()) * sigma;
                if (o.sqrMagnitude <= radius * radius) return center + o;
            }
            return center + Random.insideUnitCircle * radius;   // 只有 sigmaFraction 極大時才會走到
        }

        /// <summary>專注度條與目標區共用的專注度：原始值經 focusCurveExponent 曲線，需更專注才接近 100%。</summary>
        float GameFocus()
        {
            return Mathf.Pow(Mathf.Clamp01(hub.Focus), Mathf.Max(0.1f, focusCurveExponent));
        }

        void UpdateHud()
        {
            hud.SetFocus(GameFocus(), SwayOn, hub.focusSource == SignalSource.External ? EegFocusNote() : null);
            hud.SetHeart(hub.Bpm, HeartOn);
            UpdateCalibrationScreen();
            WatchBlinkCalibration();

            if (state == State.PlayerAim)
            {
                float prog = Mathf.InverseLerp(aimStartTime, cooldownUntil, Time.time);
                bool ready = Time.time >= cooldownUntil;
                string hint = hub.blinkSource == SignalSource.Simulated ? L.T("（空白鍵 / 滑鼠左鍵）", " (Space / left click)") : "";
                string finish = checkoutIds.Count > 0 ? L.T("　｜　<color=#ffe814>亮黃區＝一鏢結束</color>", "  |  <color=#ffe814>Yellow = finish in one dart</color>") : "";
                if (MenuPending) hud.SetThrowPrompt(true, 0f, "<color=#ffb040>" + L.T("眨眼回選單，移開取消", "Blink to return to the menu, move away to cancel") + "</color>");
                else hud.SetThrowPrompt(true, prog, (ready ? L.T("眨眼射出", "Blink to throw") + hint : L.T("準備中…", "Get ready…")) + finish);
            }
            else hud.SetThrowPrompt(false, 0f, "");

            string modeName = ControlModeName(mode, true);   // 改版：「視線」改稱「手指」
            string udpState = !udp.Listening ? "<color=#ff7070>" + L.T("無法開啟", "cannot open") + "</color>"
                : Time.time - udp.LastPacketTime < 2f ? "<color=#70ff90>" + L.T("接收中", "receiving") + "</color>" : L.T("等待資料", "waiting");
            string handSuffix = handLauncher != null || hub.HandStatus != "" ? L.T("　<b>手部</b> ", "  <b>Hand</b> ") + HandStatusText() : "";
            string ecgSuffix = ecgLauncher != null || hub.EcgStatus != "" ? "　<b>ECG</b> " + EcgStatusText() : "";
            if (L.En)
                hud.SetInfo(
                    "<b>Mode [M]</b>  " + modeName + "\n" +
                    "<b>Signal sources</b> (number keys switch simulated / external)\n" +
                    "  [7] Aim: " + Src(hub.gazeSource, "mouse") + handSuffix + "\n" +
                    "  [8] Focus: " + Src(hub.focusSource, "↑↓ or wheel") + "\n" +
                    "  [9] Heart: " + Src(hub.heartSource, "←→ BPM") + ecgSuffix + "\n" +
                    "  [0] Blink: " + Src(hub.blinkSource, "Space / left click") + "\n" +
                    "<b>UDP :" + udp.port + "</b>  " + udpState + "  <b>EEG</b>  " + EegText() + "\n" +
                    "[R] Back to menu  [H] Hide / show this help");
            else
            hud.SetInfo(
                "<b>模式 [M]</b>  " + modeName + "\n" +
                "<b>訊號來源</b>（按數字鍵切換 模擬 / 外部）\n" +
                "  [7] 瞄準：" + Src(hub.gazeSource, "滑鼠") + handSuffix + "\n" +
                "  [8] 專注：" + Src(hub.focusSource, "↑↓ 或滾輪") + "\n" +
                "  [9] 心跳：" + Src(hub.heartSource, "←→ 調 BPM") + ecgSuffix + "\n" +
                "  [0] 眨眼：" + Src(hub.blinkSource, "空白鍵 / 左鍵") + "\n" +
                "<b>UDP :" + udp.port + "</b>  " + udpState + "　<b>EEG</b>  " + EegText() + "\n" +
                "[R] 回主選單　[H] 隱藏 / 顯示此說明");
        }

        /// <summary>尚未收到程式狀態時，說明自動啟動到哪一步 (詳細原因在 Status，按 7 / 9 時顯示)。</summary>
        static string LauncherText(BridgeLauncher launcher, string retryKey)
        {
            if (launcher == null) return L.T("未連線", "not connected");
            switch (launcher.State)
            {
                case BridgeLauncher.Phase.Idle:
                case BridgeLauncher.Phase.Starting: return L.T("啟動中…", "starting…");
                case BridgeLauncher.Phase.Failed:
                    return launcher.Running || launcher.RestartScheduled
                        ? "<color=#ffb060>" + L.T("已結束，稍後重新啟動…", "exited, restarting soon…") + "</color>"
                        : "<color=#ff7070>" + L.T("未執行", "not running") + "</color>" + L.T("（按 " + retryKey + " 重試）", " (press " + retryKey + " to retry)");
                default: return L.T("未連線", "not connected");
            }
        }

        /// <summary>程式還沒送過狀態，或已經沒有訊息而啟動器正在重啟 / 已放棄：顯示啟動器的說明。</summary>
        static bool ShowLauncher(string status, bool connected, BridgeLauncher launcher)
        {
            return status == "" || (!connected && launcher != null && launcher.State == BridgeLauncher.Phase.Failed);
        }

        string EcgStatusText()
        {
            if (ShowLauncher(hub.EcgStatus, hub.EcgConnected, ecgLauncher)) return LauncherText(ecgLauncher, "9");
            if (!hub.EcgConnected)
                return hub.EcgStatus == "stopped" ? L.T("已停止", "stopped") : "<color=#ff7070>" + L.T("中斷", "lost") + "</color>";
            string sim = hub.EcgSource == "simulate" ? L.T("（模擬訊號）", " (simulated)") : "";
            switch (hub.EcgStatus)
            {
                case "tracking": return "<color=#70ff90>" + L.T("追蹤中", "tracking") + "</color>" + sim;
                case "warmup":
                case "waiting_for_beat": return L.T("學習訊號中…", "learning signal…") + sim;
                case "no_recent_beat": return "<color=#ffb060>" + L.T("沒有心跳", "no heartbeat") + "</color>" + sim;
                case "interference":
                case "invalid_or_clipped":
                case "voltage_step": return "<color=#ffb060>" + L.T("訊號不良", "poor signal") + "</color>" + sim;
                case "data_gap":
                case "backlog_discarded":
                case "read_stall":
                case "processing_stall":
                case "no_data": return "<color=#ff7070>" + L.T("資料中斷", "data gap") + "</color>" + sim;
                case "error": return "<color=#ff7070>" + L.T("錯誤", "error") + "</color>";
                default: return hub.EcgStatus + sim;
            }
        }

        string HandStatusText()
        {
            if (ShowLauncher(hub.HandStatus, hub.HandConnected, handLauncher)) return LauncherText(handLauncher, "7");
            if (!hub.HandConnected)
                return hub.HandStatus == "stopped" ? L.T("已停止", "stopped") : "<color=#ff7070>" + L.T("中斷", "lost") + "</color>";
            switch (hub.HandStatus)
            {
                case "tracking": return "<color=#70ff90>" + L.T("追蹤中", "tracking") + "</color>";
                case "no_hand": return "<color=#ffb060>" + L.T("未偵測到手", "no hand detected") + "</color>";
                case "no_camera": return "<color=#ff7070>" + L.T("找不到攝影機", "no camera") + "</color>";
                case "error": return "<color=#ff7070>" + L.T("錯誤", "error") + "</color>";
                default: return hub.HandStatus;
            }
        }

        // ------------------------------------------------------------ EEG 狀態 (game_bridge.py)

        /// <summary>左下角說明中的 EEG 狀態，後面附上本次校正結果。</summary>
        string EegText()
        {
            string sp = L.T("　", "  ");
            string cal = hub.EegCalibrationResult == "ok" ? sp + L.T("校正良好", "calibration good")
                : hub.EegCalibrationResult == "poor" ? sp + "<color=#ffb060>" + L.T("校正不佳", "calibration poor") + "</color>"
                : hub.EegCalibrationResult == "failed" ? sp + "<color=#ff7070>" + L.T("校正失敗", "calibration failed") + "</color>" : "";
            string blink = blinkCalResult == "ok" ? sp + L.T("眨眼良好", "blink good")
                : blinkCalResult == "poor" ? sp + "<color=#ffb060>" + L.T("眨眼不佳", "blink poor") + "</color>"
                : blinkCalResult == "failed" ? sp + "<color=#ff7070>" + L.T("眨眼失敗", "blink failed") + "</color>" : "";
            return EegStatusText() + cal + blink;
        }

        string EegStatusText()
        {
            if (hub.EegStatus == "")
                return eegLauncher != null && eegLauncher.Status != ""
                    ? (eegLauncher.State == EegBridgeLauncher.Phase.Failed ? "<color=#ff7070>" + eegLauncher.Status + "</color>" : eegLauncher.Status)
                    : L.T("未連線", "not connected");
            if (!hub.EegConnected)
                return hub.EegStatus == "stopped" ? L.T("已停止", "stopped") : "<color=#ff7070>" + L.T("中斷", "lost") + "</color>";
            switch (hub.EegStatus)
            {
                case "ok": return "<color=#70ff90>" + L.T("正常", "OK") + "</color>";
                case "uncertain": return "<color=#70ff90>" + L.T("正常", "OK") + "</color>" + L.T(" (不確定)", " (uncertain)");
                case "warming_up": return L.T("收集中 ", "warming up ") + Mathf.RoundToInt(hub.EegProgress * 100f) + "%";
                case "searching": return SearchingText(true);
                case "calibrating": return "<color=#70d0ff>" + L.T("校正中", "calibrating") + "</color>";
                case "calibrated": return L.T("校正結束", "calibration finished");
                case "blink_ok": return L.T("眨眼校正完成", "blink calibration done");
                case "blink_poor": return "<color=#ffb060>" + L.T("眨眼校正不佳", "blink calibration poor") + "</color>";
                case "blink_failed": return "<color=#ff7070>" + L.T("眨眼校正失敗", "blink calibration failed") + "</color>";
                case "poor_signal": return "<color=#ff7070>" + L.T("接觸不良", "poor contact") + "</color>";
                case "stale": return "<color=#ff7070>" + L.T("收訊中斷", "signal lost") + "</color>";
                case "waiting_for_signal_status": return L.T("等待裝置", "waiting for device");
                case "gap_rewarming": return L.T("資料中斷，重新收集", "data gap, warming up again");
                case "invalid_sample": return L.T("數值異常，重新收集", "invalid data, warming up again");
                case "sampling_rate_mismatch": return "<color=#ff7070>" + L.T("取樣率異常", "wrong sampling rate") + "</color>";
                case "flat_signal": return "<color=#ff7070>" + L.T("訊號平坦", "flat signal") + "</color>";
                case "analysis_delayed": return L.T("分析延遲", "analysis delayed");
                case "ended": return L.T("重播結束", "replay ended");
                case "error": return "<color=#ff7070>" + L.T("錯誤", "error") + "</color>";
                default: return hub.EegStatus;
            }
        }

        /// <summary>專注度條標題下的警示；null = 訊號正常。沒有新的 focus 時遊戲沿用上一個值。</summary>
        string EegFocusNote()
        {
            if (hub.EegStatus == "") return null;   // 其他只送 focus 的來源 (例如 bci_udp.py 假資料)
            if (!hub.EegConnected) return L.T("EEG 未連線", "EEG offline");
            switch (hub.EegStatus)
            {
                case "ok":
                case "uncertain":
                case "calibrated":
                case "blink_ok":
                case "blink_poor":
                case "blink_failed":
                    return null;
                case "warming_up": return L.T("收集中 ", "warming ") + Mathf.RoundToInt(hub.EegProgress * 100f) + "%";
                case "calibrating": return L.T("校正中", "calibrating");
                case "searching": return hub.EegSignal == "busy" ? L.T("頭戴被佔用", "headset busy") : L.T("尋找頭戴中", "searching");
                case "poor_signal": return L.T("接觸不良", "poor contact");
                default: return L.T("訊號中斷", "signal lost");
            }
        }

        /// <summary>eeg searching：尚未連上頭戴的原因 (game_bridge.py --port auto --wait-for-headset)。</summary>
        string SearchingText(bool color)
        {
            string t;
            switch (hub.EegSignal)
            {
                case "busy": t = L.T("頭戴被其他程式佔用（例如 115-1_brainlink.exe），請關閉該程式", "The headset is used by another program (e.g. 115-1_brainlink.exe); close that program"); break;
                case "not_found": t = L.T("找不到頭戴：請開機並確認已在藍牙設定配對，持續尋找中…", "Headset not found: turn it on and pair it in Bluetooth settings; still searching…"); break;
                case "lost": t = L.T("頭戴斷線，重新尋找中…", "Headset disconnected, searching again…"); break;
                default: t = L.T("尋找 BrainLink 頭戴中…", "Searching for the BrainLink headset…"); break;
            }
            return color && hub.EegSignal == "busy" ? "<color=#ffb060>" + t + "</color>" : t;
        }

        bool EegCalibrating { get { return hub.EegConnected && hub.EegStatus == "calibrating"; } }

        /// <summary>主選單 [E]：請 game_bridge.py 重新做個人校正，校正畫面由 UpdateCalibrationScreen() 顯示。</summary>
        /// <summary>送出校正要求；回傳是否已送出 (改版：校正流程依此決定要不要等待校正開始)。</summary>
        bool RequestEegCalibration()
        {
            if (!hub.EegConnected || !udp.HasEegSender)
            {
                if (eegLauncher != null && eegLauncher.Retry())
                    hud.Notice(L.T("重新啟動 EEG 程式…", "Restarting the EEG program…"), new Color(0.45f, 0.82f, 1f), 2f);
                else if (eegLauncher != null && eegLauncher.Status != "")
                    hud.Notice(eegLauncher.Status, new Color(1f, 0.45f, 0.35f), 4f);
                else
                    hud.Notice(L.T("EEG 未連線：請先執行 game_bridge.py（run_windows.cmd 選 4 或 5）", "EEG not connected: run game_bridge.py first (run_windows.cmd, option 4 or 5)"), new Color(1f, 0.45f, 0.35f), 3f);
                return false;
            }
            if (hub.EegStatus == "searching")
            {
                hud.Notice(L.T("尚未連上頭戴：", "Headset not connected yet: ") + SearchingText(false), new Color(1f, 0.45f, 0.35f), 4f);
                return false;
            }
            if (udp.SendToEeg("calibrate"))
            {
                hud.Notice(L.T("開始 EEG 校正…", "Starting EEG calibration…"), new Color(0.45f, 0.82f, 1f), 1.5f);
                return true;
            }
            hud.Notice(L.T("無法送出校正要求", "Could not send the calibration request"), new Color(1f, 0.45f, 0.35f), 3f);
            return false;
        }

        /// <summary>主選單 [E] 後面的說明：連線狀態與本次校正結果。</summary>
        string EegMenuNote()
        {
            if (!hub.EegConnected || !udp.HasEegSender)
            {
                if (eegLauncher == null) return "　<color=#8a9099>" + L.T("（EEG 未連線）", "(EEG not connected)") + "</color>";
                if (eegLauncher.State == EegBridgeLauncher.Phase.Failed) return "　<color=#ff7070>" + L.T("（EEG 程式未執行，按 E 重試）", "(EEG program not running, select to retry)") + "</color>";
                return "　<color=#8a9099>" + L.T("（啟動 EEG 程式中…）", "(starting EEG program…)") + "</color>";
            }
            if (hub.EegStatus == "searching")
                return "　<color=#8a9099>" + (hub.EegSignal == "busy" ? L.T("（頭戴被其他程式佔用）", "(headset used by another program)") : L.T("（尋找頭戴中）", "(searching for headset)")) + "</color>";
            if (blinkCalResult == "poor" || blinkCalResult == "failed")
            {
                if (hub.EegCalibrationResult == "failed") return "　<color=#ff7070>" + L.T("（校正失敗，請重做）", "(calibration failed, please redo)") + "</color>";
                return blinkCalResult == "poor" ? "　<color=#ffb060>" + L.T("（眨眼校正不佳，建議重做）", "(blink calibration poor, redo suggested)") + "</color>"
                                                : "　<color=#ff7070>" + L.T("（眨眼校正失敗，沿用原本的眨眼門檻）", "(blink calibration failed, keeping the old threshold)") + "</color>";
            }
            switch (hub.EegCalibrationResult)
            {
                case "ok": return "　<color=#70ff90>" + L.T("（校正良好）", "(calibration good)") + "</color>";
                case "poor": return "　<color=#ffb060>" + L.T("（校正不佳，建議重做）", "(calibration poor, redo suggested)") + "</color>";
                case "failed": return "　<color=#ff7070>" + L.T("（校正失敗，請重做）", "(calibration failed, please redo)") + "</color>";
                default: return L.T("　（放鬆、專注、刻意眨眼各一段）", "(relax, focus, then deliberate blinks)");
            }
        }

        static bool EegSignalBad(string s)
        {
            return s == "poor_signal" || s == "stale" || s == "waiting_for_signal_status" ||
                   s == "sampling_rate_mismatch" || s == "flat_signal" || s == "error";
        }

        /// <summary>game_bridge.py 校正時 (啟動時 --calibrate，或主選單按 E)，顯示放鬆 / 專注 / 眨眼指示與進度。
        /// 第 3 段 (Blink) 只有 game_bridge.py 做眨眼校正時才會出現 (--no-blink-calibration、--blink-threshold 時沒有)。</summary>
        void UpdateCalibrationScreen()
        {
            if (!hub.EegConnected || hub.EegStatus != "calibrating")
            {
                hud.HideCalibration();
                blinkCueShown = 0;
                return;
            }
            string phase = hub.EegCalibrationPhase;
            bool blink = phase == "Blink";
            if (!blink) blinkCueShown = 0;
            string body = L.En
                ? (blink ? "Step 3: deliberate blinks. When you see \"BLINK!\", close your eyes hard and open them (" + blinkCalCount + " times); blink normally otherwise"
                   : phase == "Focus" ? "Step 2: focus. Stare at the bullseye below, as if you were aiming"
                   : "Step 1: relax. Look at the board and relax; keep your eyes open, don't try to focus")
                : blink
                ? "步驟 3：刻意眨眼　看到「眨！」就用力閉眼再張開，共 " + blinkCalCount + " 次；其他時候正常眨眼"
                : phase == "Focus" ? "步驟 2：專注　專心盯著下方靶心，像瞄準時一樣"
                : "步驟 1：放鬆　睜眼看著鏢靶放鬆，不要閉眼、不要刻意專注";
            int pct = Mathf.RoundToInt(hub.EegProgress * 100f);
            hud.ShowCalibration(L.T("EEG 個人校正", "EEG calibration"), body, hub.EegProgress,
                (EegSignalBad(hub.EegSignal) ? "<color=#ff7070>" + L.T("訊號不良，暫停錄製，請調整頭戴", "Poor signal, recording paused: adjust the headset") + "</color>" : L.T("錄製中", "Recording"))
                + L.T("　" + pct + "%　　[Esc] 取消校正", "  " + pct + "%    [Esc] cancel"));
            if (blink) BlinkCue();
        }

        /// <summary>
        /// Blink 階段的節拍：錄製時間平均分成 blinkCalCount + 1 段，在每段交界顯示「眨！」並發出聲音
        /// (預設 15 秒、5 次 → 每 2.5 秒一次，頭尾各留空)。進度依實際錄到的乾淨訊號前進，訊號不良時提示也會暫停。
        /// </summary>
        void BlinkCue()
        {
            int n = Mathf.Max(1, blinkCalCount);
            int due = Mathf.Min(n, Mathf.FloorToInt(hub.EegProgress * (n + 1)));
            if (due <= blinkCueShown) return;
            blinkCueShown = due;
            hud.Popup(L.T("眨！", "BLINK!"), new Color(1f, 0.86f, 0.35f), 0.7f);
            sfx.Hit();
        }

        /// <summary>
        /// game_bridge.py 在眨眼校正結束時送 eeg blink_ok|blink_poor|blink_failed [門檻] (緊接在 eeg calibrated 之後)。
        /// 結果放在狀態字裡，現有的 UdpSignalReceiver 不必修改；這裡偵測狀態剛變成 blink_* 的那一刻。
        /// </summary>
        void WatchBlinkCalibration()
        {
            string s = hub.EegStatus ?? "";
            if (s == prevEegStatus) return;
            prevEegStatus = s;
            if (!s.StartsWith("blink_")) return;
            blinkCalResult = s.Substring(6);
            bool focusOk = hub.EegCalibrationResult == "ok";
            string focusText = focusOk ? L.T("EEG 校正完成", "EEG calibration complete") : L.T("專注度校正不佳", "Focus calibration poor");
            // 取代剛才 OnEegCalibrated 的訊息：專注度與眨眼校正的結果一起顯示
            if (blinkCalResult == "ok")
                hud.Notice(focusText + L.T("，眨眼門檻已設定", "; blink threshold set"),
                    focusOk ? new Color(0.45f, 1f, 0.6f) : new Color(1f, 0.7f, 0.35f), 2.5f);
            else if (blinkCalResult == "poor")
                hud.Notice(focusText + L.T("；眨眼校正不佳：下次請眨得更用力", "; blink calibration poor: blink harder next time"), new Color(1f, 0.7f, 0.35f), 3.5f);
            else
                hud.Notice(focusText + L.T("；眨眼校正失敗，沿用原本的門檻", "; blink calibration failed, keeping the old threshold"), new Color(1f, 0.45f, 0.35f), 4f);
        }

        static string Src(SignalSource s, string simHint)
        {
            return s == SignalSource.Simulated ? L.T("模擬（" + simHint + "）", "simulated (" + simHint + ")") : "<color=#70d0ff>" + L.T("外部 UDP", "external UDP") + "</color>";
        }

        // ------------------------------------------------------------ 鏡頭

        void SetCamera(Vector3 pos, Vector3 look) { camPosTarget = pos; camLookTarget = look; }

        void UpdateCamera()
        {
            // 改版：視角轉換與慢動作跟拍時由協程直接控制 camPos / camLook
            if (!camOverride)
            {
                camPos = Vector3.SmoothDamp(camPos, camPosTarget, ref camPosVel, 0.16f);
                camLook = Vector3.SmoothDamp(camLook, camLookTarget, ref camLookVel, 0.16f);
            }
            shake = Mathf.MoveTowards(shake, 0f, Time.deltaTime * 2.5f);
            ApplyCamera();
        }

        void ApplyCamera()
        {
            Transform t = scene.cam.transform;
            t.position = camPos + (shake > 0f ? Random.insideUnitSphere * (shake * shake * 0.06f) : Vector3.zero);
            t.rotation = Quaternion.LookRotation((camLook - camPos).normalized, Vector3.up);
        }

        // ------------------------------------------------------------ 遊戲流程

        // GameLoop、MenuPhase (黑板選單)、ResultPhase (賽後報告) 在 DartsGameFlow.cs

        /// <summary>
        /// 每次心跳的抖動幅度 (靶面單位)：BPM 不超過 heartBpmPivot 時為 heartAmplitude，之後每多 1 BPM
        /// 乘上 heartBpmGrowth (指數增加)，最多 heartMaxAmplitude；最後乘上難度 [B] 的倍率。
        /// </summary>
        public float HeartAmplitude(float bpm)
        {
            float over = Mathf.Max(0f, bpm - heartBpmPivot);
            float a = Mathf.Min(heartAmplitude * Mathf.Pow(Mathf.Max(1f, heartBpmGrowth), over), heartMaxAmplitude);
            return a * HeartDifficultyScale(cpuLevel);
        }

        float HeartDifficultyScale(CpuLevel level)
        {
            return level == CpuLevel.Pro ? heartScalePro : level == CpuLevel.Hard ? heartScaleHard : heartScaleNovice;
        }

        /// <summary>Cricket 的回合數：Pro 較短。</summary>
        int CricketRounds(CpuLevel level) { return level == CpuLevel.Pro ? cricketRoundsPro : cricketRounds; }

        /// <summary>Cricket 對電腦時玩家開局先得的分數。</summary>
        int CricketHandicap(CpuLevel level)
        {
            return level == CpuLevel.Pro ? cricketHandicapPro : level == CpuLevel.Hard ? cricketHandicapHard : cricketHandicapNovice;
        }

        /// <summary>讓分的說明：「玩家先得 60 分」「電腦先得 50 分」「不讓分」。</summary>
        static string HandicapText(int h)
        {
            return h > 0 ? L.T("玩家先得 " + h + " 分", "player starts +" + h) : h < 0 ? L.T("電腦先得 " + (-h) + " 分", "CPU starts +" + (-h)) : L.T("不讓分", "no handicap");
        }

        /// <summary>電腦出手的標準差 (靶面單位)。</summary>
        float CpuSigma(CpuLevel level)
        {
            return level == CpuLevel.Pro ? cpuProSpread : level == CpuLevel.Hard ? cpuHardSpread : cpuSpread;
        }

        static string CpuLevelName(CpuLevel level)
        {
            return level == CpuLevel.Pro ? "Pro" : level == CpuLevel.Hard ? "Hard" : "Novice";
        }

        static string CpuLevelNote(CpuLevel level)
        {
            return level == CpuLevel.Pro ? L.T("≈ PDC 世界前 50 名", "≈ PDC world top 50")
                : level == CpuLevel.Hard ? "≈ DARTSLIVE Rt17" : L.T("新手", "beginner");
        }

        IEnumerator PlayPhase()
        {
            music.PlayGame();
            // 改版：比賽開始 → 顯示比賽介面、開始記錄 (賽後報告)
            matchRunning = true;
            hud.SetGameHudVisible(true);
            BeginRecording();
            pointer.NotifyScreenChange();
            int players = cpuOpponent ? 2 : 1;
            winner = -1;
            hud.ClearDartRows();
            if (cricket)
            {
                cpuBot = null;
                cricketBot = cpuOpponent ? CricketBot.Get(CpuSigma(cpuLevel)) : null;
                int handicap = cpuOpponent ? CricketHandicap(cpuLevel) : 0;
                cricketState = new CricketState(players, handicap);
                roundsThisGame = CricketRounds(cpuLevel);
                cricketLook = 1;
                SceneBuilder.ApplyTheme(scene, true);
                UpdateCricketColors();
                hud.SetGameText(cpuOpponent ? "Cricket · " + HandicapText(handicap) : L.T("Cricket · 練習", "Cricket · practice"));
                hud.SetTotalLabel(L.T("標記", "Marks"));
                hud.ShowCricket(true, cpuOpponent);
                hud.SetCricket(cricketState, 0);
            }
            else
            {
                cricketState = null;
                cricketBot = null;
                // Hard / Pro 的瞄準表依結鏢方式而定，開局時在背景執行緒開始計算，玩家第一回合結束前就會算好
                cpuBot = !cpuOpponent || cpuLevel == CpuLevel.Novice ? null
                    : CpuBot.Get(cpuLevel == CpuLevel.Pro ? cpuProSpread : cpuHardSpread, doubleOut);
                remaining[0] = remaining[1] = startScore;
                roundsThisGame = maxRounds;
                cricketLook = 0;
                SceneBuilder.ApplyTheme(scene, false);
                ResetCricketColors();
                hud.SetGameInfo(startScore, doubleOut);
                hud.SetTotalLabel(L.T("小計", "Total"));
                hud.ShowCricket(false, false);
            }
            ShowScores(0);

            for (int r = 1; r <= roundsThisGame && winner < 0; r++)
            {
                round = r;
                hud.SetRound(round, roundsThisGame);
                for (int p = 0; p < players && winner < 0; p++)
                    yield return Turn(p);
            }

            // 回合用完：01 = 剩餘分數較低者獲勝；Cricket = 分數 → 封閉標記數。-2 代表平手 / 未完成
            if (winner < 0)
            {
                if (cricket) winner = cricketState.LimitWinner();
                else if (players == 2 && remaining[0] != remaining[1]) winner = remaining[0] < remaining[1] ? 0 : 1;
                else winner = -2;
            }
        }

        /// <summary>計分列：01 = 剩餘分數；Cricket = 分數 (含讓分)，單人練習 = 已封閉幾個目標。</summary>
        void ShowScores(int active)
        {
            if (!cricket || cricketState == null) { hud.SetScores(remaining, active, cpuOpponent); return; }
            if (cpuOpponent)
                hud.SetScores(new[] { cricketState.points[0].ToString(), cricketState.points[1].ToString() }, active, true);
            else
                hud.SetScores(new[] { cricketState.ClosedCount(0) + "/" + CricketState.Count, "" }, active, false);
        }

        IEnumerator Turn(int p)
        {
            bool cpu = p == 1;
            activePlayer = p;
            state = State.Between;
            ShowScores(p);
            if (cricket) hud.SetCricket(cricketState, p);
            hud.ClearDartRows();
            SetCamera(cpu ? CpuCamPos : AimCamPos, Vector3.zero);
            hud.Popup(cpu ? L.T("電腦回合（" + CpuLevelName(cpuLevel) + "）", "CPU turn (" + CpuLevelName(cpuLevel) + ")") : L.T("玩家回合", "Your turn"), Color.white, 0.9f);
            yield return new WaitForSeconds(cpu ? 1.0f : 0.8f);

            int turnStart = remaining[p];
            turnMarks = 0;
            for (int i = 0; i < 3; i++)
            {
                hud.SetCurrentRow(i);
                yield return ThrowDart(p, i, turnStart);

                DartHit hit = Board.Evaluate(thrown);
                turnOver = false;
                bool bullShow = cricket ? ScoreCricket(p, i, hit) : Score01(p, i, hit, turnStart);
                if (turnOver)
                {
                    yield return new WaitForSeconds(turnOverWait);
                    break;
                }

                // 紅心的燈光秀要多留一點時間
                if (bullShow) yield return new WaitForSeconds(cpu ? 0.6f : 0.5f);
                yield return new WaitForSeconds(cpu ? 0.5f : 1.1f);
                if (!cpu) SetCamera(AimCamPos, Vector3.zero);
            }

            state = State.Between;
            SetCamera(cpu ? CpuCamPos : AimCamPos, Vector3.zero);
            yield return new WaitForSeconds(0.7f);
            ClearTurnObjects();
        }

        /// <summary>瞄準 (玩家等眨眼 / 電腦計算) 並讓飛鏢飛到落點，落點存在 thrown。兩種遊戲共用。</summary>
        IEnumerator ThrowDart(int p, int i, int turnStart)
        {
            bool cpu = p == 1;
            Vector3 from;
            bool critical;   // 改版：出鏢瞬間靶上有結束區亮著 → 這一鏢可能結束比賽 (慢動作，不管會不會打中)
            if (!cpu)
            {
                // ---- 玩家瞄準，等待眨眼 ----
                blinkRequested = false;
                aimStartTime = Time.time;
                cooldownUntil = Time.time + blinkCooldown;
                state = State.PlayerAim;
                while (!blinkRequested) yield return null;
                // 落點 = 以瞄準點為中心、截斷在目標區內的高斯分布
                thrown = SampleLanding(aimPoint, ZoneRadius, landingSigma);
                LastThrowTarget = thrown;
                critical = checkoutIds.Count > 0;   // 狀態改成 Flying 之前檢查 (之後結束區會被清掉)
                criticalIds.Clear(); criticalIds.AddRange(checkoutIds);
                RecordThrow(p, i, aimPoint, ZoneRadius, critical, critical && slowMotion.enableSlowMotion);
                keepCheckout = critical && slowMotion.enableSlowMotion;   // 改版：飛行中結束區保持亮著
                state = State.Flying;

                Transform ct = scene.cam.transform;
                from = ct.position + ct.forward * 0.9f - ct.up * 0.55f + ct.right * 0.3f;
                // 鏡頭以瞄準處為中心稍微推向鏢靶
                Vector2 c = Vector2.ClampMagnitude(thrown, 1.2f) * 0.55f;
                SetCamera(new Vector3(c.x, c.y, -3.7f), new Vector3(c.x, c.y, 0f));
            }
            else
            {
                // ---- 電腦快速出手 ----
                state = State.CpuTurn;
                yield return new WaitForSeconds(0.35f);
                if (cricket) thrown = cricketBot.Throw(cricketState, p, cpuRng);
                else
                {
                    while (cpuBot != null && !cpuBot.Ready) yield return null;   // 瞄準表在背景計算，通常開局後就算好了
                    thrown = cpuBot != null ? cpuBot.Throw(remaining[p], 3 - i, turnStart, cpuRng) : CpuAim(remaining[p]);
                }
                from = new Vector3(-0.4f, -0.7f, -6.5f);
                critical = checkoutIds.Count > 0;
                criticalIds.Clear(); criticalIds.AddRange(checkoutIds);
                // 電腦的瞄準點沒有另外保存：記錄中的瞄準點 = 落點，目標區 = 0
                RecordThrow(p, i, thrown, 0f, critical, critical && slowMotion.enableSlowMotion && slowMotion.forCpu);
            }

            Dart dart = Dart.Create(scene.dartRoot,
                cpu ? new Color(0.85f, 0.15f, 0.15f) : new Color(0.15f, 0.45f, 0.95f),
                cpu ? new Color(1f, 0.85f, 0.2f) : new Color(1f, 0.3f, 0.6f));
            darts.Add(dart);
            sfx.Throw();
            Vector3 to = new Vector3(thrown.x, thrown.y, 0f);
            // 改版：關鍵鏢慢動作 (玩家；電腦要在 SlowMotion.forCpu 開啟)，鏡頭跟著飛鏢、停在落點前
            bool slow = critical && slowMotion.enableSlowMotion && (!cpu || slowMotion.forCpu);
            float dur = cpu ? 0.22f : flightTime;
            if (slow)
            {
                dur = slowMotion.FlightDuration;
                slowMotion.Begin();
                StartCoroutine(FollowDart(dart, from, to));
            }
            yield return dart.Fly(from, to, dur, cpu ? 0.22f : 0.4f);
            if (keepCheckout) { keepCheckout = false; ClearCheckout(); checkoutKey = -1; }   // 改版：落地才熄掉結束區
            dart.StartCoroutine(dart.Wobble());
            if (slow)
            {
                StopFollow();
                slowMotion.EndAfterHit();
                // 打中結束區：加一下閃光；沒打中就直接恢復
                if (slowMotion.hitFlash && criticalIds.Contains(Board.Evaluate(thrown).segmentId))
                    hud.Flash(new Color(1f, 0.9f, 0.55f, 0.45f), 0.45f);
            }
        }

        static bool IsBull(DartHit hit) { return hit.ring == Ring.InnerBull || hit.ring == Ring.OuterBull; }

        /// <summary>命中音效並讓被打中的分區亮燈 (flash = 先閃爍幾下；紅心 / 爆鏢由燈光秀接手)。</summary>
        void LightHit(DartHit hit, bool flash)
        {
            if (hit.segmentId >= 0)
            {
                sfx.Hit();
                HoldSegment(hit.segmentId, flash);
            }
            else sfx.Miss();
        }

        /// <summary>紅心：金色大字、閃光與燈光秀。</summary>
        void BullShow(DartHit hit, bool cpu, string text)
        {
            bool inner = hit.ring == Ring.InnerBull;
            hud.Popup(text, new Color(1f, 0.86f, 0.35f), cpu ? 0.9f : 1.3f);
            hud.Flash(new Color(1f, 0.85f, 0.4f, inner ? 0.4f : 0.28f), 0.6f);
            lightShow.Bull(inner);
            sfx.Bull(inner);
            shake = inner ? 0.8f : 0.55f;
        }

        /// <summary>01 計分 (爆鏢、雙倍出)。回傳是否播放紅心燈光秀；爆鏢 / 歸零時設定 turnOver。</summary>
        bool Score01(int p, int i, DartHit hit, int turnStart)
        {
            bool cpu = p == 1;
            int after = remaining[p] - hit.score;
            bool bust = after < 0 || (doubleOut && (after == 1 || (after == 0 && !hit.IsDouble)));
            bool bull = IsBull(hit);
            LightHit(hit, !bull && !bust);
            hud.SetDartRow(i, hit.ZoneName, hit.score.ToString(), bust);
            RecordResult(hit, bust ? 0 : hit.score, bust ? 0 : hit.score,
                CricketState.ShortName(hit) + (bust ? L.T(" 爆鏢", " bust") : " " + hit.score));   // 改版：賽後報告

            if (bust)
            {
                remaining[p] = turnStart; // 爆鏢：本回合不計分
                hud.SetScores(remaining, p, cpuOpponent);
                hud.SetTurnTotal("BUST", true);
                hud.Popup(L.T("爆鏢 BUST", "BUST"), new Color(1f, 0.35f, 0.3f), 1.5f);
                hud.Flash(new Color(1f, 0.1f, 0.08f, 0.45f), 0.7f);
                lightShow.Bust();
                sfx.Bust();
                shake = 1f;
                turnOver = true;
                turnOverWait = 1.7f;
                return false;
            }

            remaining[p] = after;
            hud.SetScores(remaining, p, cpuOpponent);
            hud.SetTurnTotal((turnStart - after).ToString(), false);
            if (bull) BullShow(hit, cpu, hit.PopupText);
            else hud.Popup(hit.PopupText, hit.ring == Ring.Miss ? new Color(0.8f, 0.8f, 0.8f) : Color.white, cpu ? 0.6f : 1.0f);

            if (after == 0)
            {
                winner = p;
                sfx.Win();
                turnOver = true;
                turnOverWait = 1.6f;
                StartWinCelebration(p);   // 改版：玩家獲勝 → 刷光、閃爍、YOU WIN (DartsGameFlow.cs)
            }
            return bull;
        }

        /// <summary>Cricket 計分：標記、封閉、得分。回傳是否播放紅心燈光秀；獲勝時設定 turnOver。</summary>
        bool ScoreCricket(int p, int i, DartHit hit)
        {
            bool cpu = p == 1;
            CricketThrow r = cricketState.Apply(p, hit);
            // 改版：賽後報告 (得分欄 = 有效標記)
            RecordResult(hit, r.marks, r.points, CricketState.ShortName(hit) +
                (r.closedNow ? L.T(" 封閉", " closed") : r.points > 0 ? " +" + r.points : r.marks > 0 ? " " + r.marks + L.T("標", "M") : ""));
            bool bullShow = IsBull(hit) && !r.wasted;      // 有效的紅心才放燈光秀
            LightHit(hit, !bullShow);
            turnMarks += r.marks;

            string zone = CricketState.ShortName(hit) + (r.points > 0 ? "  <size=20><color=#ffd760>+" + r.points + "</color></size>" : "");
            string pts = r.marks > 0 ? r.marks.ToString() : "<color=#ffffff66>0</color>";
            hud.SetDartRow(i, zone, pts, false);
            hud.SetTurnTotal(turnMarks.ToString(), false);
            ShowScores(p);
            hud.SetCricket(cricketState, p);

            Color own = p == 0 ? cricketPlayerColor : cricketCpuColor;
            string text;
            Color color;
            if (r.closedNow)
            {
                text = CricketState.TargetName(r.target) + L.T(" 封閉", " CLOSED") + (r.points > 0 ? " +" + r.points : "");
                color = Color.Lerp(own, Color.white, 0.35f);
                UpdateCricketColors();
                own.a = 0.16f;
                if (!bullShow) hud.Flash(own, 0.35f);
            }
            else if (r.points > 0) { text = "+" + r.points; color = new Color(1f, 0.84f, 0.38f); }
            else if (r.marks > 0) { text = hit.PopupText; color = Color.white; }
            else
            {
                // 出界、1～14、或已經沒有作用的目標
                text = r.wasted ? CricketState.TargetName(r.target) + L.T(" 已封閉", " already closed") : hit.PopupText;
                color = new Color(0.7f, 0.7f, 0.7f);
            }
            if (bullShow) BullShow(hit, cpu, text);
            else hud.Popup(text, color, cpu ? 0.6f : 1.0f);

            if (cricketState.HasWon(p))
            {
                winner = p;
                sfx.Win();
                turnOver = true;
                turnOverWait = 1.6f;
                StartWinCelebration(p);   // 改版：玩家獲勝 → 刷光、閃爍、YOU WIN (DartsGameFlow.cs)
            }
            return bullShow;
        }

        // ------------------------------------------------------------ Cricket 鏢靶外觀

        /// <summary>
        /// Cricket 的鏢靶 (像 DARTSLIVE)：還需要打的目標 (20～15、紅心) 整塊黃色，其他數字灰色 (原本的黑白紅綠都不顯示)；
        /// 只有玩家封閉的目標藍色、只有電腦封閉的紅色，雙方都封閉 (死區) 變回灰色 (單人練習時封閉就是藍色)。
        /// 這是分區的底色 (SegmentView.idle)，命中亮白光與燈光秀結束後都會回到這個顏色。
        /// </summary>
        void UpdateCricketColors()
        {
            if (cricketState == null) return;
            BuildCricketMats();
            bool busy = lightShow != null && lightShow.Busy;
            foreach (KeyValuePair<int, SegmentView> kv in scene.segments)
            {
                int id = kv.Key;
                SegmentView v = kv.Value;
                bool bullSeg = id == Board.OuterBullId || id == Board.InnerBullId;
                int sector = bullSeg ? -1 : id / 4;
                int t = bullSeg ? CricketState.Bull : CricketState.TargetIndex(Board.Numbers[sector]);
                int ring = id == Board.InnerBullId || (!bullSeg && (id % 4 == 1 || id % 4 == 3)) ? 1 : 0;   // 三倍、雙倍、內紅心
                Material m;
                bool c0 = t >= 0 && cricketState.Closed(0, t), c1 = t >= 0 && cricketState.players == 2 && cricketState.Closed(1, t);
                if (t < 0 || (c0 && c1))
                    m = ring == 1 ? cricketMats[2][2] : cricketMats[2][sector >= 0 && sector % 2 == 0 ? 0 : 1];
                else if (c0) m = cricketMats[0][ring];
                else if (c1) m = cricketMats[1][ring];
                else m = cricketMats[3][ring];
                v.idle = m;
                v.idleLit = cricketMats[4][0];
                if (!busy) v.renderer.sharedMaterial = v.Resting;
            }
        }

        /// <summary>[玩家藍、電腦紅、灰色 (深 / 淺 / 倍數區)、目標黃、亮燈白]；單倍區較暗 / 較淡，倍數區較亮。</summary>
        void BuildCricketMats()
        {
            if (cricketMats != null) return;
            cricketMats = new Material[5][];
            Color[] own = { cricketPlayerColor, cricketCpuColor };
            for (int k = 0; k < 2; k++)
                cricketMats[k] = new[] { Mats.Unlit(Color.Lerp(Color.black, own[k], 0.8f)), Mats.Unlit(Color.Lerp(own[k], Color.white, 0.18f)) };
            Color g = cricketGreyColor;
            cricketMats[2] = new[] { Mats.Unlit(Color.Lerp(Color.black, g, 0.62f)), Mats.Unlit(g), Mats.Unlit(Color.Lerp(Color.black, g, 0.42f)) };
            cricketMats[3] = new[] { Mats.Unlit(Color.Lerp(cricketTargetColor, Color.white, 0.5f)), Mats.Unlit(cricketTargetColor) };
            cricketMats[4] = new[] { Mats.Unlit(new Color(1f, 1f, 0.95f)) };
        }

        /// <summary>主選單選到 / 取消 Cricket 時，鏢靶與機台外觀立刻跟著切換 (預覽)。</summary>
        void ShowCricketLook(bool on)
        {
            cricketLook = on ? 1 : 0;
            SceneBuilder.ApplyTheme(scene, on);
            if (on)
            {
                cricketState = new CricketState(cpuOpponent ? 2 : 1);
                UpdateCricketColors();
            }
            else
            {
                cricketState = null;
                ResetCricketColors();
            }
        }

        /// <summary>一個 Cricket 目標包含的分區：數字的內外單倍、三倍、雙倍；紅心 = 內外紅心。</summary>
        static IEnumerable<int> CricketSegments(int target)
        {
            if (target == CricketState.Bull)
            {
                yield return Board.OuterBullId;
                yield return Board.InnerBullId;
                yield break;
            }
            int sector = Board.SectorOf(CricketState.Targets[target]);
            for (int k = 0; k < 4; k++) yield return sector * 4 + k;
        }

        /// <summary>把所有分區的底色還原 (回主選單、開新局)。</summary>
        void ResetCricketColors()
        {
            if (scene == null) return;
            foreach (KeyValuePair<int, SegmentView> kv in scene.segments)
            {
                if (kv.Value.idle == null && kv.Value.idleLit == null) continue;
                kv.Value.idle = null;
                kv.Value.idleLit = null;
                if (lightShow == null || !lightShow.Busy) kv.Value.renderer.sharedMaterial = kv.Value.Resting;
            }
        }

        // ------------------------------------------------------------ 結束區提示

        /// <summary>
        /// 回合中 (玩家瞄準、電腦出手) 輪到的一方剩餘分數可以一鏢歸零時，讓那些分區閃爍。
        /// 飛行、計分與燈光秀 (紅心 / 爆鏢) 期間不顯示，以免和命中的亮燈混在一起；
        /// 燈光秀結束時會把分區還原，所以每幀重新套用。
        /// </summary>
        void UpdateCheckout()
        {
            bool active = showCheckout && !cricket && (state == State.PlayerAim || state == State.CpuTurn || (keepCheckout && state == State.Flying))
                          && (lightShow == null || !lightShow.Busy);
            int rem = remaining[activePlayer];
            int key = active ? rem * 2 + (doubleOut ? 1 : 0) : -1;
            if (key != checkoutKey)
            {
                ClearCheckout();
                checkoutKey = key;
                if (active) CheckoutSegments(rem, doubleOut, checkoutIds);
            }
            if (checkoutIds.Count == 0) return;
            if (checkoutMat == null) checkoutMat = Mats.Unlit(checkoutColor);
            Mats.SetColor(checkoutMat, checkoutColor);
            bool on = !checkoutBlink || Mathf.Repeat(Time.time * Mathf.Max(0.1f, checkoutBlinkHz), 1f) < 0.6f;
            for (int i = 0; i < checkoutIds.Count; i++)
            {
                SegmentView v;
                if (!scene.segments.TryGetValue(checkoutIds[i], out v)) continue;
                Material want = on ? checkoutMat : v.Resting;
                if (v.renderer.sharedMaterial != want) v.renderer.sharedMaterial = want;
            }
        }

        /// <summary>停止閃爍並還原分區 (燈光秀進行中由燈光秀負責還原)。</summary>
        void ClearCheckout()
        {
            if (lightShow == null || !lightShow.Busy)
            {
                for (int i = 0; i < checkoutIds.Count; i++)
                {
                    SegmentView v;
                    if (scene.segments.TryGetValue(checkoutIds[i], out v))
                        v.renderer.sharedMaterial = v.Resting;
                }
            }
            checkoutIds.Clear();
        }

        /// <summary>
        /// 下一鏢打中就剛好歸零的分區 (與計分的爆鏢判定一致)：
        /// 任意出 = 單倍 (內外兩塊)、雙倍、三倍、外紅心 25、內紅心 50 中分數等於剩餘分數者；
        /// 雙倍出 = 只有雙倍區與內紅心 (50)。剩餘分數 &gt; 60 時沒有。
        /// </summary>
        public static void CheckoutSegments(int rem, bool doubleOut, List<int> ids)
        {
            ids.Clear();
            if (rem <= 0 || rem > 60) return;
            for (int s = 0; s < 20; s++)
            {
                int n = Board.Numbers[s];
                if (!doubleOut && n == rem)
                {
                    ids.Add(Board.SegmentId(s, Ring.InnerSingle));
                    ids.Add(Board.SegmentId(s, Ring.OuterSingle));
                }
                if (!doubleOut && n * 3 == rem) ids.Add(Board.SegmentId(s, Ring.Triple));
                if (n * 2 == rem) ids.Add(Board.SegmentId(s, Ring.Double));
            }
            if (!doubleOut && rem == 25) ids.Add(Board.OuterBullId);
            if (rem == 50) ids.Add(Board.InnerBullId);
        }

        /// <summary>讓被命中的分區在本回合保持亮燈；flash = 是否先閃爍幾下。</summary>
        void HoldSegment(int segmentId, bool flash)
        {
            SegmentView v;
            if (!scene.segments.TryGetValue(segmentId, out v)) return;
            v.held = true;
            if (flash) StartCoroutine(FlashSegment(v));
            else v.renderer.sharedMaterial = v.Lit;
        }

        IEnumerator FlashSegment(SegmentView v)
        {
            for (int i = 0; i < 3; i++)
            {
                v.renderer.sharedMaterial = v.Lit;
                yield return new WaitForSeconds(0.08f);
                v.renderer.sharedMaterial = v.Rest;
                yield return new WaitForSeconds(0.06f);
            }
            v.renderer.sharedMaterial = v.Lit;
        }

        void ClearTurnObjects()
        {
            for (int i = 0; i < darts.Count; i++)
                if (darts[i] != null) Destroy(darts[i].gameObject);
            darts.Clear();
            foreach (KeyValuePair<int, SegmentView> kv in scene.segments)
            {
                kv.Value.held = false;
                kv.Value.renderer.sharedMaterial = kv.Value.Rest;
            }
            if (lightShow != null) lightShow.StopAndReset();
            shake = 0f;
        }

        /// <summary>Cricket 結算：勝負原因、分數 (含讓分)、MPR。</summary>
        void CricketResult(out string title, out string body)
        {
            CricketState s = cricketState;
            if (L.En) { CricketResultEn(out title, out body); return; }
            if (!cpuOpponent)
            {
                title = winner == 0 ? "完成！" : "回合用完";
                body = winner == 0 ? "第 " + round + " 回合封閉全部目標"
                                   : "封閉 " + s.ClosedCount(0) + "/" + CricketState.Count + " 個目標";
                body += "\nMPR " + s.Mpr(0).ToString("0.00") + "（" + s.totalMarks[0] + " 標記 / " + s.darts[0] + " 鏢）";
                return;
            }
            title = winner == 0 ? "玩家獲勝！" : winner == 1 ? "電腦獲勝" : "平手";
            if (winner >= 0 && s.HasWon(winner))
                body = "第 " + round + " 回合" + (winner == 0 ? "玩家" : "電腦") + "封閉全部目標";
            else
                body = "回合用完：" + (s.points[0] != s.points[1] ? "分數高者獲勝"
                    : winner >= 0 ? "分數相同，封閉標記多者獲勝" : "分數與封閉標記都相同");
            int h = CricketHandicap(cpuLevel);
            body += "\n分數　玩家 " + s.points[0] + (h > 0 ? "（含開局 " + h + "）" : "") +
                    "　｜　電腦 " + s.points[1] + (h < 0 ? "（含開局 " + (-h) + "）" : "") +
                    "\nMPR　玩家 " + s.Mpr(0).ToString("0.00") + "　｜　電腦 " + s.Mpr(1).ToString("0.00");
        }

        /// <summary>CricketResult 的英文版。</summary>
        void CricketResultEn(out string title, out string body)
        {
            CricketState s = cricketState;
            if (!cpuOpponent)
            {
                title = winner == 0 ? "Complete!" : "Out of rounds";
                body = winner == 0 ? "All targets closed in round " + round
                                   : "Closed " + s.ClosedCount(0) + "/" + CricketState.Count + " targets";
                body += "\nMPR " + s.Mpr(0).ToString("0.00") + " (" + s.totalMarks[0] + " marks / " + s.darts[0] + " darts)";
                return;
            }
            title = winner == 0 ? "You win!" : winner == 1 ? "CPU wins" : "Draw";
            if (winner >= 0 && s.HasWon(winner))
                body = (winner == 0 ? "You" : "The CPU") + " closed every target in round " + round;
            else
                body = "Out of rounds: " + (s.points[0] != s.points[1] ? "higher score wins"
                    : winner >= 0 ? "scores tied, more marks wins" : "score and marks both tied");
            int h = CricketHandicap(cpuLevel);
            body += "\nScore  You " + s.points[0] + (h > 0 ? " (incl. " + h + " head start)" : "") +
                    "  |  CPU " + s.points[1] + (h < 0 ? " (incl. " + (-h) + " head start)" : "") +
                    "\nMPR  You " + s.Mpr(0).ToString("0.00") + "  |  CPU " + s.Mpr(1).ToString("0.00");
        }

        // ------------------------------------------------------------ 電腦對手

        Vector2 CpuAim(int rem)
        {
            Vector2 c;
            if (rem == 50) c = Vector2.zero;
            else if (rem <= 40 && rem % 2 == 0) c = Board.Center(Ring.Double, rem / 2);
            else if (!doubleOut && rem <= 20) c = Board.Center(Ring.OuterSingle, rem);
            else if (!doubleOut && rem <= 60 && rem % 3 == 0) c = Board.Center(Ring.Triple, rem / 3);
            else if (rem < 40) c = Board.Center(Ring.OuterSingle, 1);            // 奇數：先打 1 變偶數
            else if (rem <= 60) c = Board.Center(Ring.OuterSingle, Mathf.Clamp(rem - 40, 1, 20));
            else c = Board.Center(Ring.Triple, 20);
            return c + new Vector2(Gauss(), Gauss()) * cpuSpread;
        }

        static float Gauss()
        {
            float u1 = Mathf.Max(1e-6f, Random.value), u2 = Random.value;
            return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
        }
    }

    /// <summary>場景中沒有 DartsGame 時自動建立一個，讓新專案按 Play 就能玩。</summary>
    static class Bootstrap
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Init()
        {
            if (DartsGame.Instance == null)
                new GameObject("BCI Darts").AddComponent<DartsGame>();
        }
    }
}
