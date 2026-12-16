// DartsGame 的改版流程 (partial class，原本的規則與計分仍在 DartsGame.cs)：
//   黑板選單 → (視角轉換) → 比賽 → 賽後報告 → 再來一局 / 回選單；EEG 校正：轉到瞄準視角 → 校正 → 停 2 秒 → 轉回黑板。
//   「指標 + 眨眼」(BlinkPointer)、比賽中的「選單」按鈕、校正中的「取消校正」按鈕、心跳與心流氛圍 (Atmosphere)、
//   關鍵鏢慢動作 (SlowMotion)、比賽記錄與報告 (MatchRecorder / ReportView) 都在這裡串接。
//   所有鍵盤操作仍然有效 (備援)。
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BciDarts
{
    public partial class DartsGame
    {
        [Header("改版：黑板選單、視角轉換、報告")]
        [Tooltip("視角轉換 (黑板 ↔ 鏢靶) 的時間 (秒)")]
        public float transitionTime = 1.5f;
        [Tooltip("視角轉換時的步伐晃動幅度 (公尺)，0 = 關閉")]
        public float walkBob = 0.018f;
        [Tooltip("比賽結束時把記錄存成 CSV / JSON (persistentDataPath/reports)")]
        public bool saveReports = true;
        [Tooltip("瞄準中指標超過這個半徑 (靶面單位，雙倍區外緣 = 1) 就是離開鏢靶：準心換成手，可以移到右上角「選單」；這時眨眼不射鏢")]
        public float offBoardRadius = 1.3f;
        [Tooltip("手部追蹤：這個半徑 (靶面單位) 內指標與手 1:1 (瞄準手感不變)，外面才放大")]
        public float handExactRadius = 1.05f;
        [Tooltip("手部追蹤：比賽中指標離開鏢靶後的放大倍率 (x / y)，手稍微移出鏢靶就能到右上角的「選單」。1 = 不放大")]
        public Vector2 handOffBoardGain = new Vector2(4f, 3f);

        enum MenuChoice { None, Start, Calibrate }

        BlinkPointer pointer;
        BlackboardMenu board;
        Atmosphere atmosphere;
        SlowMotion slowMotion;
        MatchRecorder recorder;
        ReportView report;
        WinCelebration winFx;
        PointerTarget menuButtonTarget;
        MenuChoice menuChoice;
        int reportChoice;              // 1 = 再來一局、2 = 回選單
        bool replayRequested, firstMenu = true, calibFlowActive, inTransition, camOverride, matchRunning, followDart;
        DartRecord pendingDart;
        Text boardHint, boardStatus, boardEegNote, boardLevelNote, boardSummary, boardOutLabel;
        readonly List<int> criticalIds = new List<int>();

        /// <summary>目前在黑板選單 (可以操作)。</summary>
        public bool InBlackboardMenu { get { return state == State.Menu && !calibFlowActive && !inTransition; } }
        /// <summary>比賽中「選單」按鈕待確認：此時眨眼回選單，不射鏢。</summary>
        /// <summary>致勝的一鏢命中：玩家獲勝就開始慶祝，鏡頭拉回看整個鏢靶，回合結束的等待改成慶祝的鏢靶段落。</summary>
        void StartWinCelebration(int p)
        {
            if (p != 0 || winFx == null || !winFx.enableCelebration) return;
            SetCamera(AimCamPos, Vector3.zero);
            winFx.Play(cpuOpponent);
            turnOverWait = Mathf.Max(turnOverWait, winFx.BoardTime);
        }

        bool MenuPending { get { return pointer != null && pointer.ConfirmPending && pointer.Hovered == menuButtonTarget; } }
        /// <summary>瞄準中指標在鏢靶外 (超過 offBoardRadius)：準心換成手，眨眼不射鏢。由 UpdateAim 更新。</summary>
        bool OffBoard { get; set; }
        System.Func<Vector2, Vector2> gameReachFn;

        /// <summary>
        /// 比賽中的指標位置 (手部追蹤)：鏢靶附近 (handExactRadius 內) 和手 1:1，外面每軸放大 handOffBoardGain 倍。
        /// 準心與螢幕上的手用同一個位置，所以手移出鏢靶時準心連續地變成手，再往右上就是「選單」。滑鼠不放大。
        /// </summary>
        Vector2 GameReach(Vector2 vp)
        {
            if (pointer == null || !pointer.handInput || scene == null || scene.cam == null) return vp;
            Camera c = scene.cam;
            Vector3 o = c.WorldToViewportPoint(Vector3.zero);
            float ex = Mathf.Abs(c.WorldToViewportPoint(new Vector3(handExactRadius, 0f, 0f)).x - o.x);
            float ey = Mathf.Abs(c.WorldToViewportPoint(new Vector3(0f, handExactRadius, 0f)).y - o.y);
            return new Vector2(Mathf.Clamp01(o.x + Stretch(vp.x - o.x, ex, handOffBoardGain.x)),
                               Mathf.Clamp01(o.y + Stretch(vp.y - o.y, ey, handOffBoardGain.y)));
        }

        static float Stretch(float d, float inner, float gain)
        {
            float a = Mathf.Abs(d);
            return a <= inner ? d : Mathf.Sign(d) * (inner + (a - inner) * Mathf.Max(1f, gain));
        }

        // ------------------------------------------------------------ 建立

        void InitRevamp(Font font)
        {
            pointer = gameObject.AddComponent<BlinkPointer>();
            pointer.hub = hub;
            pointer.cam = scene.cam;

            board = BlackboardMenu.Build(transform, scene, font);
            board.pointer = pointer;
            pointer.boardCanvas = board.Canvas;

            // 螢幕上的手：獨立的 Overlay Canvas，蓋在 HUD 之上
            GameObject pc = new GameObject("PointerCanvas", typeof(RectTransform));
            pc.transform.SetParent(transform, false);
            Canvas c = pc.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay;
            c.sortingOrder = 50;
            CanvasScaler sc = pc.AddComponent<CanvasScaler>();
            sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            sc.referenceResolution = new Vector2(1920f, 1080f);
            sc.matchWidthOrHeight = 0.5f;
            pointer.screenCanvas = (RectTransform)pc.transform;
            pointer.screenCursor = HandCursor.Create(pc.transform, false, 66f, font, 24);

            BuildBoardMenu();
            pointer.boardCursor = HandCursor.Create(board.Canvas, true, 84f, board.KaiFont, 34);
            board.FinishLayout();

            atmosphere = GetComponent<Atmosphere>();
            if (atmosphere == null) atmosphere = gameObject.AddComponent<Atmosphere>();
            try { atmosphere.Init(scene.cam, music); }
            catch (System.Exception e) { Debug.LogWarning("[BciDarts] 後製特效初始化失敗 (專案不是 URP?)：" + e.Message); }
            slowMotion = GetComponent<SlowMotion>();
            if (slowMotion == null) slowMotion = gameObject.AddComponent<SlowMotion>();
            slowMotion.music = music;
            recorder = new MatchRecorder();
            winFx = GetComponent<WinCelebration>();
            if (winFx == null) winFx = gameObject.AddComponent<WinCelebration>();
            winFx.Init(scene, hud, sfx, lightShow, font);

            report = ReportView.Build(hud.Canvas.transform, font);
            report.pointer = pointer;
            AddScreenButton(report.ReplayButton, () => report.Visible, () => reportChoice = 1);
            AddScreenButton(report.MenuButton, () => report.Visible, () => reportChoice = 2);
            AddScreenButton(report.NextButton, () => report.Visible, () => { report.NextPage(); pointer.NotifyScreenChange(); });

            menuButtonTarget = pointer.Add(new PointerTarget
            {
                rect = hud.MenuButtonRect, surface = PointerSurface.Screen, kind = TargetKind.Confirm, dwell = 1f, padding = 6f,
                enabled = () => matchRunning && (state == State.PlayerAim || state == State.CpuTurn || state == State.Between) && !slowMotion.Active,
                hint = () => L.T("眨眼回選單，移開取消", "Blink: back to menu · move away: cancel"), onSelect = AbortToMenu
            });
            pointer.Add(new PointerTarget
            {
                rect = hud.CancelButtonRect, surface = PointerSurface.Screen, kind = TargetKind.Hold, dwell = 2f, padding = 6f,
                enabled = () => calibFlowActive && hud.CalibrationVisible && EegCalibrating, onSelect = CancelCalibration
            });
            pointer.Selected += t => { if (t.surface == PointerSurface.Board) sfx.Chalk(); else sfx.Click(); };
        }

        void AddScreenButton(RectTransform r, System.Func<bool> en, System.Action act)
        {
            pointer.Add(new PointerTarget { rect = r, surface = PointerSurface.Screen, kind = TargetKind.Blink, padding = 4f, enabled = en, onSelect = act });
        }

        ChalkButton BoardOption(string label, Vector2 center, Vector2 size, int fontSize, System.Func<bool> selected, System.Action select,
                                System.Func<bool> enabled = null, Color? color = null, bool framed = false, string en = null)
        {
            ChalkButton b = board.AddButton(label, center, size, fontSize, color ?? BlackboardMenu.ChalkWhite, framed);
            if (en != null) L.Bind(b.text, label, en, board.InkFont);   // 中英文切換
            b.isSelected = selected;
            b.isEnabled = enabled;
            b.onSelect = select;
            pointer.Add(new PointerTarget
            {
                rect = b.rect, surface = PointerSurface.Board, kind = TargetKind.Blink, dwell = 0.25f, padding = 10f, tag = b,
                enabled = () => InBlackboardMenu && b.Enabled, onSelect = select
            });
            return b;
        }

        /// <summary>黑板選單的內容 (畫布座標：原點在中心，寬 1700、高 980)。每個項目高度 ≥ 100 (約畫面高度的 8～9%)，另加 10 的命中邊界。</summary>
        void BuildBoardMenu()
        {
            Color W = BlackboardMenu.ChalkWhite, Y = BlackboardMenu.ChalkYellow, P = BlackboardMenu.ChalkPink, B = BlackboardMenu.ChalkBlue;
            Vector2 left = new Vector2(0f, 0.5f);
            BoardText("BCI 飛鏢", "BCI Darts", new Vector2(-800, 478), new Vector2(700, 120), 92, W, TextAnchor.UpperLeft, new Vector2(0f, 1f));
            // 語言 (中文 / English)：選了立刻切換整個遊戲的文字
            BoardOption("中文", new Vector2(120, 425), new Vector2(170, 100), 46, () => !L.En, () => L.Set(Language.Zh));
            BoardOption("English", new Vector2(320, 425), new Vector2(210, 100), 44, () => L.En, () => L.Set(Language.En));
            board.Decor.Chalk(new List<Vector2> { new Vector2(-800, 358), new Vector2(-600, 352), new Vector2(-420, 356) }, 6f, Y, 21, 2f);
            board.Decor.Chalk(new List<Vector2> { new Vector2(-790, 344), new Vector2(-520, 341) }, 3.5f, Y, 22, 1.5f);
            // 手繪的靶與飛鏢 (右上角)
            Vector2 tc = new Vector2(690, 385);
            board.Decor.Chalk(StrokeGraphic.Ellipse(tc, 72, 70, 40), 4.5f, W, 31, 1.5f, false);
            board.Decor.Chalk(StrokeGraphic.Ellipse(tc, 46, 45, 32), 4f, P, 32, 1.2f, false);
            board.Decor.Chalk(StrokeGraphic.Ellipse(tc, 16, 16, 18), 5f, Y, 33, 1f, false);
            board.Decor.Chalk(new List<Vector2> { tc + new Vector2(-150, 70), tc + new Vector2(-14, 6) }, 5f, B, 34, 1f);
            board.Decor.Chalk(new List<Vector2> { tc + new Vector2(-150, 70), tc + new Vector2(-170, 96) }, 4f, B, 35, 1f);
            board.Decor.Chalk(new List<Vector2> { tc + new Vector2(-150, 70), tc + new Vector2(-180, 62) }, 4f, B, 36, 1f);

            // 左欄：設定
            float lx = -800f;
            BoardText("遊戲", "Game", new Vector2(lx, 290), new Vector2(150, 60), 40, Y, TextAnchor.MiddleLeft, left);
            int[] scores = { 301, 501, 701 };
            for (int i = 0; i < 3; i++)
            {
                int sc = scores[i];
                BoardOption(sc.ToString(), new Vector2(-552.5f + i * 193f, 290), new Vector2(175, 100), 56,
                    () => !cricket && startScore == sc, () => { startScore = sc; cricket = false; });
            }
            BoardOption("Cricket", new Vector2(-552.5f + 3 * 193f, 290), new Vector2(175, 100), 46, () => cricket, () => cricket = true);

            boardOutLabel = BoardText("結鏢", "Out", new Vector2(lx, 165), new Vector2(150, 60), 40, Y, TextAnchor.MiddleLeft, left);
            BoardOption("任意出", new Vector2(-525, 165), new Vector2(230, 100), 48, () => !doubleOut, () => doubleOut = false, () => !cricket, null, false, "Single");
            BoardOption("雙倍出", new Vector2(-277, 165), new Vector2(230, 100), 48, () => doubleOut, () => doubleOut = true, () => !cricket, null, false, "Double");

            BoardText("電腦", "CPU", new Vector2(lx, 40), new Vector2(150, 60), 40, Y, TextAnchor.MiddleLeft, left);
            BoardOption("開啟", new Vector2(-525, 40), new Vector2(230, 100), 48, () => cpuOpponent, () => cpuOpponent = true, null, null, false, "On");
            BoardOption("關閉", new Vector2(-277, 40), new Vector2(230, 100), 48, () => !cpuOpponent, () => cpuOpponent = false, null, null, false, "Off");

            BoardText("難度", "Level", new Vector2(lx, -85), new Vector2(150, 60), 40, Y, TextAnchor.MiddleLeft, left);
            string[] lv = { "Novice", "Hard", "Pro" };
            for (int i = 0; i < 3; i++)
            {
                CpuLevel l = (CpuLevel)i;
                BoardOption(lv[i], new Vector2(-540 + i * 218f, -85), new Vector2(200, 100), 46, () => cpuLevel == l, () => cpuLevel = l);
            }
            boardLevelNote = board.AddText("", new Vector2(lx + 160, -158), new Vector2(950, 44), 28, B, TextAnchor.MiddleLeft, left);

            BoardText("控制", "Input", new Vector2(lx, -250), new Vector2(150, 60), 40, Y, TextAnchor.MiddleLeft, left);
            // 改版：瞄準用的是手指 (手部追蹤)，選項改稱「手指」
            for (int i = 0; i < 3; i++)
            {
                ControlMode m = (ControlMode)i;
                BoardOption(ControlModeName(m, false, Language.Zh), new Vector2(-505 + i * 288f, -250), new Vector2(270, 100), 40, () => mode == m, () => mode = m,
                    null, null, false, ControlModeName(m, false, Language.En));
            }

            BoardOption("EEG 個人校正", new Vector2(-560, -390), new Vector2(460, 100), 48, () => false,
                () => menuChoice = MenuChoice.Calibrate, null, B, true, "EEG Calibration");
            boardEegNote = board.AddText("", new Vector2(-310, -390), new Vector2(560, 100), 28, W, TextAnchor.MiddleLeft, left);

            // 右欄：開始遊戲 (最醒目)、目前設定、連線狀態
            BoardOption("開始遊戲", new Vector2(545, 160), new Vector2(540, 220), 92, () => false,
                () => menuChoice = MenuChoice.Start, null, Y, true, "Start");
            boardSummary = board.AddText("", new Vector2(545, 10), new Vector2(620, 90), 32, W, TextAnchor.UpperCenter, new Vector2(0.5f, 1f));
            boardStatus = board.AddText("", new Vector2(820, -478), new Vector2(560, 150), 27, W, TextAnchor.LowerRight, new Vector2(1f, 0f));
            boardHint = BoardText("手移動指標　眨眼選擇", "Point by hand · blink to select", new Vector2(70, -455), new Vector2(620, 60), 40, P, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f));
        }

        /// <summary>黑板上的固定文字 (中英文各一，英文用手寫字型)。</summary>
        Text BoardText(string zh, string en, Vector2 pos, Vector2 size, int fontSize, Color c, TextAnchor align, Vector2 pivot)
        {
            return L.Bind(board.AddText(zh, pos, size, fontSize, c, align, pivot), zh, en, board.InkFont);
        }

        /// <summary>控制模式的名稱 (改版：「視線」改稱「手指」)。full = 較完整的說明 (目前設定、左下說明)。</summary>
        static string ControlModeName(ControlMode m, bool full, Language lang)
        {
            bool en = lang == Language.En;
            if (m == ControlMode.GazeOnly) return en ? "Finger" : "手指";
            if (m == ControlMode.GazeEeg) return full ? (en ? "Finger + EEG focus" : "手指 + EEG 專注") : (en ? "Finger+EEG" : "手指+EEG");
            return full ? (en ? "Finger + EEG focus + ECG heart" : "手指 + EEG 專注 + ECG 心跳") : (en ? "Finger+EEG+ECG" : "手指+EEG+ECG");
        }

        static string ControlModeName(ControlMode m, bool full) { return ControlModeName(m, full, L.Current); }

        /// <summary>黑板右下角的 EEG 狀態：只寫一句短的 (詳細原因在左下說明 [H])。</summary>
        string BoardEegStatus()
        {
            if (hub.EegConnected && hub.EegStatus == "searching")
            {
                switch (hub.EegSignal)
                {
                    case "busy": return "<color=#ffb060>" + L.T("頭戴被其他程式佔用", "headset used by another program") + "</color>";
                    case "not_found": return L.T("找不到頭戴", "headset not found");
                    case "lost": return L.T("頭戴斷線", "headset disconnected");
                    default: return L.T("尋找頭戴中…", "searching for headset…");
                }
            }
            if (hub.EegStatus == "" && eegLauncher != null && eegLauncher.State == BridgeLauncher.Phase.Failed)
                return "<color=#ff7070>" + L.T("程式未執行", "program not running") + "</color>";
            if (hub.EegStatus == "" && eegLauncher != null && eegLauncher.Status != "")
                return L.T("啟動中…", "starting…");
            return EegStatusText();
        }

        static void SetText(Text t, string s) { if (t != null && t.text != s) t.text = s; }

        /// <summary>黑板上會變的文字：難度說明、EEG 校正結果、目前設定、連線狀態。</summary>
        void RefreshBoard()
        {
            int h = CricketHandicap(cpuLevel);
            string dot = L.T("・", " · ");
            SetText(boardLevelNote, (cpuOpponent ? L.T("電腦 ", "CPU ") + CpuLevelNote(cpuLevel) : L.T("電腦對手關閉", "no CPU opponent")) +
                dot + L.T("心跳抖動 ×", "heart shake ×") + HeartDifficultyScale(cpuLevel).ToString("0.0#") +
                (cricket ? dot + CricketRounds(cpuLevel) + L.T(" 回合", " rounds") + (cpuOpponent ? dot + HandicapText(h) : "") : ""));
            string outLbl = L.T("結鏢", "Out");
            SetText(boardOutLabel, cricket ? "<color=#bfc4bc80>" + outLbl + "</color>" : outLbl);
            SetText(boardEegNote, EegMenuNote().Trim('　'));
            string modeName = ControlModeName(mode, true);
            string game = cricket ? "Cricket" + (cpuOpponent ? "" : L.T("（練習）", " (practice)"))
                                  : startScore + dot + (doubleOut ? L.T("雙倍出", "double out") : L.T("任意出", "single out"));
            SetText(boardSummary, game + dot + (cpuOpponent ? L.T("對電腦 ", "vs CPU ") + CpuLevelName(cpuLevel) : L.T("單人", "solo")) +
                "\n<size=26>" + L.T("控制：", "Input: ") + modeName + "</size>");
            string ecgSim = hub.heartSource == SignalSource.Simulated ? "　<color=#ffd070>" + L.T("（遊戲用鍵盤模擬）", "(keyboard simulation)") + "</color>" : "";
            SetText(boardStatus, "<size=24>EEG　" + BoardEegStatus() + "\nECG　" + EcgStatusText() + ecgSim + "\n" + L.T("手部　", "Hand　") + HandStatusText() + "</size>");
            // 會變的文字：中文用標楷體、英文用手寫字型
            Font f = L.En ? board.InkFont : board.KaiFont;
            foreach (Text t in new[] { boardLevelNote, boardEegNote, boardSummary, boardStatus })
                if (t != null && t.font != f) t.font = f;
            if (boardHint != null && boardHint.gameObject.activeSelf != firstMenu) boardHint.gameObject.SetActive(firstMenu);
        }

        // ------------------------------------------------------------ 流程

        IEnumerator GameLoop()
        {
            while (true)
            {
                if (!replayRequested) yield return MenuPhase();
                replayRequested = false;
                yield return PlayPhase();
                // 玩家獲勝：等慶祝 (刷光、閃爍、YOU WIN) 播完再顯示報告；回合用完才判定獲勝時在這裡開始
                if (winner == 0 && winFx.enableCelebration)
                {
                    if (!winFx.Busy) { SetCamera(AimCamPos, Vector3.zero); winFx.Play(cpuOpponent); }
                    while (winFx.Busy) yield return null;
                }
                yield return ResultPhase();
            }
        }

        IEnumerator MenuPhase()
        {
            state = State.Menu;
            matchRunning = false;
            music.PlayMenu();
            cricketLook = -1;
            hud.ShowCricket(false, false);
            hud.SetGameHudVisible(false);
            hud.HideOverlay();
            hud.SetMenuButton(false, 0f, false);
            report.Hide();
            menuChoice = MenuChoice.None;
            yield return null;   // 避免同一幀的按鍵直接穿透
            yield return MoveCamera(board.ViewPos, board.ViewLook);
            while (true)
            {
                // 校正 (例如 EEG 程式啟動時自動校正) 一開始就轉到鏢靶
                if (EegCalibrating) { yield return CalibrationFlow(true); continue; }

                if (InputCompat.KeyDown(KeyCode.Alpha1)) { startScore = 301; cricket = false; }
                if (InputCompat.KeyDown(KeyCode.Alpha2)) { startScore = 501; cricket = false; }
                if (InputCompat.KeyDown(KeyCode.Alpha3)) { startScore = 701; cricket = false; }
                if (InputCompat.KeyDown(KeyCode.Alpha4)) cricket = true;
                if (InputCompat.KeyDown(KeyCode.D) && !cricket) doubleOut = !doubleOut;
                if (InputCompat.KeyDown(KeyCode.C)) cpuOpponent = !cpuOpponent;
                if (InputCompat.KeyDown(KeyCode.B)) cpuLevel = (CpuLevel)(((int)cpuLevel + 1) % 3);
                if (InputCompat.KeyDown(KeyCode.E)) menuChoice = MenuChoice.Calibrate;
                if (InputCompat.KeyDown(KeyCode.L)) L.Toggle();   // 中英文切換
                if (InputCompat.KeyDown(KeyCode.Return) || InputCompat.KeyDown(KeyCode.KeypadEnter)) menuChoice = MenuChoice.Start;

                if (cricketLook != (cricket ? 1 : 0)) ShowCricketLook(cricket);
                RefreshBoard();

                if (menuChoice == MenuChoice.Start) break;
                if (menuChoice == MenuChoice.Calibrate)
                {
                    menuChoice = MenuChoice.None;
                    firstMenu = false;
                    yield return CalibrationFlow(false);
                    continue;
                }
                yield return null;
            }
            firstMenu = false;
            RefreshBoard();
            yield return MoveCamera(AimCamPos, Vector3.zero);
        }

        /// <summary>EEG 個人校正：轉到瞄準視角 → (送出校正要求) → 等校正結束 → 停 2 秒顯示結果 → 轉回黑板。</summary>
        IEnumerator CalibrationFlow(bool alreadyRunning)
        {
            calibFlowActive = true;
            yield return MoveCamera(AimCamPos, Vector3.zero);
            bool ok = true;
            if (!alreadyRunning)
            {
                // 抵達後才送出校正要求 (沿用原本的檢查與失敗提示)
                ok = RequestEegCalibration();
                if (ok)
                {
                    float until = Time.unscaledTime + 6f;
                    while (!EegCalibrating && Time.unscaledTime < until) yield return null;
                    if (!EegCalibrating)
                    {
                        ok = false;
                        hud.Notice(L.T("EEG 程式沒有開始校正，請確認頭戴已連上", "The EEG program did not start calibrating: check that the headset is connected"), new Color(1f, 0.45f, 0.35f), 3f);
                    }
                }
            }
            if (ok)
                while (EegCalibrating) yield return null;
            yield return new WaitForSecondsRealtime(ok ? 2f : 2.5f);   // 顯示結果
            calibFlowActive = false;
            yield return MoveCamera(board.ViewPos, board.ViewLook);
        }

        /// <summary>取消校正 (Esc 或「取消校正」按鈕停留 2 秒)。</summary>
        void CancelCalibration()
        {
            if (udp.SendToEeg("calibrate cancel")) hud.Notice(L.T("取消校正…", "Cancelling calibration…"), new Color(0.45f, 0.82f, 1f), 1.5f);
            else hud.Notice(L.T("無法送出取消要求", "Could not send the cancel request"), new Color(1f, 0.45f, 0.35f), 3f);
        }

        /// <summary>
        /// 視角轉換：ease-in-out，位置走一條往玩家這側彎的弧線 (不會穿過機台或靶)，加極小的步伐晃動。
        /// 轉換期間不顯示準心、不接受射鏢與選取；用 unscaled 時間。
        /// </summary>
        IEnumerator MoveCamera(Vector3 toPos, Vector3 toLook)
        {
            if ((camPos - toPos).sqrMagnitude < 1e-4f && (camLook - toLook).sqrMagnitude < 1e-3f)
            {
                camPosTarget = toPos; camLookTarget = toLook;
                yield break;
            }
            inTransition = true;
            camOverride = true;
            pointer.BeginTransition();
            Vector3 p0 = camPos;
            Quaternion r0 = Quaternion.LookRotation((camLook - camPos).normalized, Vector3.up);
            Quaternion r1 = Quaternion.LookRotation((toLook - toPos).normalized, Vector3.up);
            Vector3 ctrl = (p0 + toPos) * 0.5f + new Vector3(0f, 0f, -1.3f);
            float dur = Mathf.Max(0.2f, transitionTime);
            float t = 0f;
            while (t < 1f)
            {
                t = Mathf.Min(1f, t + Time.unscaledDeltaTime / dur);
                float e = t * t * t * (t * (t * 6f - 15f) + 10f);   // smootherstep
                Vector3 a = Vector3.Lerp(p0, ctrl, e), b = Vector3.Lerp(ctrl, toPos, e);
                Vector3 pos = Vector3.Lerp(a, b, e);
                pos.y += walkBob * Mathf.Sin(e * Mathf.PI * 6f) * Mathf.Sin(e * Mathf.PI);
                Quaternion r = Quaternion.Slerp(r0, r1, e);
                camPos = pos;
                camLook = pos + r * Vector3.forward * 5f;
                yield return null;
            }
            camPos = camPosTarget = toPos;
            camLook = camLookTarget = toLook;
            camPosVel = camLookVel = Vector3.zero;
            camOverride = false;
            inTransition = false;
            pointer.EndTransition();
        }

        /// <summary>任何離開比賽的路徑 (鍵盤、選單按鈕)：還原慢動作、丟棄這場的記錄、轉回黑板。</summary>
        void AbortToMenu()
        {
            if (slowMotion != null) slowMotion.ForceRestore();
            if (winFx != null) winFx.Stop();
            if (recorder != null) recorder.Abort();
            StopAllCoroutines();
            ClearTurnObjects();
            camOverride = false;
            followDart = false;
            inTransition = false;
            calibFlowActive = false;
            matchRunning = false;
            replayRequested = false;
            if (pointer != null) pointer.EndTransition();
            if (report != null) report.Hide();
            hud.SetMenuButton(false, 0f, false);
            StartCoroutine(GameLoop());
        }

        // ------------------------------------------------------------ 每幀

        void UpdateRevamp()
        {
            if (pointer == null) return;
            // 指標使用的介面與眨眼的意義
            pointer.blocked = slowMotion.Active || (winFx != null && winFx.Busy);   // 慶祝中不顯示指標
            pointer.handLost = hub.gazeSource == SignalSource.External && hub.HandConnected && hub.HandStatus == "no_hand";
            // 手部追蹤：手能舒服移動的範圍大約只有鏢靶那麼大，指標以畫面中心放大到整個畫面
            pointer.handInput = hub.gazeSource == SignalSource.External && hub.HandConnected;
            pointer.reachOverride = null;
            pointer.screenCursorForced = false;
            if (inTransition) pointer.surface = PointerSurface.None;
            else if (InBlackboardMenu) { pointer.surface = PointerSurface.Board; pointer.consumeAllBlinks = true; }
            else if (calibFlowActive || state == State.Result || state == State.Menu)
            {
                pointer.surface = PointerSurface.Screen; pointer.consumeAllBlinks = true; pointer.screenCursorOnlyWhenPending = false;
            }
            else
            {
                // 比賽中：眨眼是射鏢；只有「選單」按鈕待確認時眨眼回選單。瞄準與飛行時不顯示手 (除非待確認)
                pointer.surface = state == State.Flying ? PointerSurface.None : PointerSurface.Screen;
                pointer.consumeAllBlinks = false;
                pointer.screenCursorOnlyWhenPending = state == State.PlayerAim;
                // 指標和準心同一個位置；離開鏢靶時準心換成手
                if (gameReachFn == null) gameReachFn = GameReach;
                pointer.reachOverride = gameReachFn;
                pointer.screenCursorForced = state == State.PlayerAim && OffBoard;
                if (pointer.forcedHint == null) pointer.forcedHint = () => L.T("右上「選單」可回選單", "Menu: top right");
            }

            bool menuBtn = matchRunning && state != State.Result;
            bool onMenu = pointer.Hovered == menuButtonTarget;
            hud.SetMenuButton(menuBtn, onMenu ? pointer.Progress : 0f, MenuPending);

            if (atmosphere != null)
                atmosphere.Tick(matchRunning && SwayOn && !EegCalibrating && state != State.Result, matchRunning && HeartOn, GameFocus());
            recorder.Tick(Snapshot);
        }

        MatchSample Snapshot()
        {
            MatchSample s = new MatchSample();
            s.focusRaw = hub.Focus;
            s.focusGame = GameFocus();
            s.bpm = hub.Bpm;
            s.eeg = hub.EegStatus == "" ? "" : hub.EegConnected ? hub.EegStatus : "disconnected";
            s.ecg = hub.EcgStatus == "" ? "" : hub.EcgConnected ? hub.EcgStatus : "disconnected";
            s.state = state.ToString();
            s.focusSim = FocusSimulated;
            s.heartSim = HeartSimulated;
            s.focusSource = FocusSourceName;
            s.heartSource = HeartSourceName;
            return s;
        }

        bool FocusSimulated { get { return hub.focusSource == SignalSource.Simulated; } }
        bool HeartSimulated { get { return hub.heartSource == SignalSource.Simulated || hub.EcgSource == "simulate"; } }
        string FocusSourceName { get { return hub.focusSource == SignalSource.Simulated ? L.T("鍵盤模擬", "keyboard simulation") : hub.EegStatus != "" ? "BrainLink EEG" : L.T("外部 UDP", "external UDP"); } }
        string HeartSourceName
        {
            get
            {
                if (hub.heartSource == SignalSource.Simulated) return L.T("鍵盤模擬", "keyboard simulation");
                return hub.EcgSource == "simulate" ? L.T("ECG 程式（模擬心電）", "ECG program (simulated ECG)")
                     : hub.EcgStatus != "" ? "ECG（" + hub.EcgSource + "）" : L.T("外部 UDP", "external UDP");
            }
        }

        // ------------------------------------------------------------ 慢動作：鏡頭跟著飛鏢

        IEnumerator FollowDart(Dart dart, Vector3 from, Vector3 to)
        {
            camOverride = true;
            followDart = true;
            float total = Mathf.Max(0.01f, Vector3.Distance(from, to));
            while (followDart && dart != null)
            {
                Vector3 d = dart.transform.position;
                float u = Mathf.Clamp01(1f - Vector3.Distance(d, to) / total);
                Vector3 chase = d + new Vector3(0.22f, 0.12f, -1.1f);
                Vector3 final = to + new Vector3(0.1f, 0.05f, -1.3f);
                Vector3 want = Vector3.Lerp(chase, final, u * u);
                Vector3 look = Vector3.Lerp(d + Vector3.forward * 1.5f, to, Mathf.SmoothStep(0f, 1f, u));
                float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.07f);
                camPos = Vector3.Lerp(camPos, want, k);
                camLook = Vector3.Lerp(camLook, look, k);
                yield return null;
            }
        }

        void StopFollow()
        {
            if (!followDart) return;
            followDart = false;
            camOverride = false;
            camPosTarget = camPos;           // 停在落點前，之後由回合流程轉回瞄準視角
            camLookTarget = camLook;
            camPosVel = camLookVel = Vector3.zero;
        }

        // ------------------------------------------------------------ 記錄

        string ModeName { get { return cricket ? "Cricket" : startScore.ToString(); } }
        /// <summary>報告中「平均得分」的單位：01 = 得分、Cricket = 標記數。</summary>
        string ScoreUnit { get { return cricket ? L.T("標記數", "marks") : L.T("得分", "score"); } }
        string ControlName { get { return ControlModeName(mode, false); } }

        void BeginRecording()
        {
            string settings = (cricket ? "Cricket" : startScore + " " + (doubleOut ? L.T("雙倍出", "double out") : L.T("任意出", "single out"))) +
                              (cpuOpponent ? L.T("，對電腦 ", ", vs CPU ") + CpuLevelName(cpuLevel) : L.T("，單人", ", solo")) + L.T("，控制：", ", input: ") + ControlName;
            recorder.Begin(ModeName, settings);
        }

        /// <summary>出鏢瞬間：記下專注度、BPM、目標區、瞄準點、是否有結束區、是否慢動作。</summary>
        void RecordThrow(int p, int i, Vector2 aim, float zoneRadius, bool checkout, bool slow)
        {
            DartRecord d = new DartRecord();
            d.cpu = p == 1;
            d.mode = ModeName;
            d.round = round;
            d.index = i + 1;
            d.t = recorder.Now;
            d.focusRaw = hub.Focus;
            d.focusGame = GameFocus();
            d.bpm = hub.Bpm;
            d.zoneRadius = zoneRadius;
            d.aim = aim;
            d.landing = thrown;
            d.checkout = checkout;
            d.slowMotion = slow;
            d.focusSim = FocusSimulated;
            d.heartSim = HeartSimulated;
            pendingDart = d;
        }

        /// <summary>計分後：分區、得分與結果 (Score01 / ScoreCricket 呼叫)。</summary>
        void RecordResult(DartHit hit, int score, int points, string result)
        {
            if (pendingDart == null) return;
            pendingDart.zone = CricketState.ShortName(hit);
            pendingDart.score = score;
            pendingDart.points = points;
            pendingDart.result = result;
            recorder.AddDart(pendingDart);
            pendingDart = null;
        }

        // ------------------------------------------------------------ 結算與報告

        IEnumerator ResultPhase()
        {
            state = State.Result;
            matchRunning = false;
            music.PlayResult();
            SetCamera(AimCamPos, Vector3.zero);
            recorder.Stop();
            string title, body;
            ResultText(out title, out body);
            MatchSummary sum = BuildSummary(title);
            string path;
            if (!saveReports) path = L.T("未存檔 (saveReports 關閉)", "Not saved (saveReports is off)");
            else
            {
                try { path = L.T("已存檔：", "Saved: ") + recorder.Save(sum); }
                catch (System.Exception e) { path = "<color=#ff7070>" + L.T("存檔失敗：", "Save failed: ") + e.Message + "</color>"; Debug.LogWarning("[BciDarts] 報告存檔失敗：" + e); }
            }
            string sub = recorder.Settings + L.T("　｜　", "  |  ") + body.Split('\n')[0];   // 詳細成績在總覽頁
            report.Show(title, sub, recorder, sum, ScoreUnit, path);
            pointer.NotifyScreenChange();
            reportChoice = 0;
            yield return new WaitForSecondsRealtime(0.5f);
            while (reportChoice == 0)
            {
                if (InputCompat.KeyDown(KeyCode.Return) || InputCompat.KeyDown(KeyCode.KeypadEnter)) reportChoice = 2;
                if (InputCompat.KeyDown(KeyCode.N)) reportChoice = 1;
                if (InputCompat.KeyDown(KeyCode.Tab)) { report.NextPage(); pointer.NotifyScreenChange(); }
                yield return null;
            }
            report.Hide();
            ClearTurnObjects();
            replayRequested = reportChoice == 1;
            pointer.NotifyScreenChange();
        }

        void ResultText(out string title, out string body)
        {
            if (cricket) { CricketResult(out title, out body); return; }
            if (winner == 0) { title = cpuOpponent ? L.T("玩家獲勝！", "You win!") : L.T("完成！", "Complete!"); body = L.T("第 " + round + " 回合結束", "Finished in round " + round); }
            else if (winner == 1) { title = L.T("電腦獲勝", "CPU wins"); body = L.T("第 " + round + " 回合結束", "Finished in round " + round); }
            else if (cpuOpponent) { title = L.T("平手", "Draw"); body = L.T("雙方剩餘分數相同", "Both have the same score left"); }
            else { title = L.T("回合用完", "Out of rounds"); body = L.T("剩餘 " + remaining[0] + " 分", remaining[0] + " points left"); }
        }

        MatchSummary BuildSummary(string title)
        {
            MatchSummary s = new MatchSummary();
            s.mode = recorder.Mode;
            s.settings = recorder.Settings;
            s.started = recorder.Started.ToString("yyyy-MM-dd HH:mm:ss");
            s.durationSeconds = recorder.Duration;
            s.result = title;
            s.rounds = round;
            List<DartRecord> pd = recorder.PlayerDarts;
            s.playerDarts = pd.Count;
            if (cricket)
            {
                CricketState c = cricketState;
                s.mainResult = cpuOpponent
                    ? L.T("分數 玩家 " + c.points[0] + "／電腦 " + c.points[1] + "，MPR 玩家 " + c.Mpr(0).ToString("0.00") + "／電腦 " + c.Mpr(1).ToString("0.00"),
                          "Score you " + c.points[0] + " / CPU " + c.points[1] + "，MPR you " + c.Mpr(0).ToString("0.00") + " / CPU " + c.Mpr(1).ToString("0.00"))
                    : L.T("封閉 ", "Closed ") + c.ClosedCount(0) + "/" + CricketState.Count + "，MPR " + c.Mpr(0).ToString("0.00");
            }
            else
            {
                float avg = pd.Count > 0 ? 3f * (startScore - remaining[0]) / pd.Count : 0f;
                s.mainResult = L.T("剩餘 玩家 " + remaining[0] + (cpuOpponent ? "／電腦 " + remaining[1] : "") + "，玩家三鏢平均 " + avg.ToString("0.0"),
                                   "Left you " + remaining[0] + (cpuOpponent ? " / CPU " + remaining[1] : "") + "，your 3-dart average " + avg.ToString("0.0"));
            }
            if (pd.Count > 0)
            {
                float f = 0f, b = 0f;
                foreach (DartRecord d in pd) { f += d.focusGame; b += d.bpm; }
                s.playerAvgFocus = f / pd.Count;
                s.playerAvgBpm = b / pd.Count;
            }
            recorder.BpmRange(out s.minBpm, out s.maxBpm);
            s.focusSimulated = recorder.AnyFocusSimulated;
            s.heartSimulated = recorder.AnyHeartSimulated;
            string simTag = L.T("（模擬）", " (simulated)");
            s.focusSource = FocusSourceName + (s.focusSimulated ? simTag : "");
            s.heartSource = HeartSourceName + (s.heartSimulated ? simTag : "");
            s.aimSource = hub.gazeSource == SignalSource.Simulated ? L.T("滑鼠", "mouse") : hub.HandConnected ? L.T("手部追蹤", "hand tracking") : L.T("外部 UDP", "external UDP");
            s.blinkSource = hub.blinkSource == SignalSource.Simulated ? L.T("滑鼠 / 空白鍵", "mouse / Space") : L.T("EEG 眨眼", "EEG blink");
            s.sentence = recorder.Sentence(ScoreUnit);
            s.beats = recorder.beats.Count;
            s.samples = recorder.samples.Count;
            return s;
        }
    }
}
