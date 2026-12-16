// 抬頭顯示 (HUD)：全部用程式碼建立，參考解析度 1920x1080，會自動隨視窗縮放。
// 版面：上方中央 = 計分列 (雙方剩餘分數 + 回合)；左側 = 本回合三鏢與小計；
// 右上 = 心跳；右側 = 專注度條；下方 = 眨眼冷卻；左下 = 操作說明；
// 另有命中分數彈出字、全螢幕閃光，以及選單/結算畫面。
using UnityEngine;
using UnityEngine.UI;

namespace BciDarts
{
    public class Hud : MonoBehaviour
    {
        static readonly Color PanelColor = new Color(0.04f, 0.05f, 0.06f, 0.84f);
        static readonly Color Accent = new Color(0.25f, 0.88f, 1f);
        static readonly Color Dim = new Color(1f, 1f, 1f, 0.6f);
        static readonly Color[] PlayerColor = { new Color(0.25f, 0.88f, 1f), new Color(1f, 0.5f, 0.38f) };

        Font font;
        Sprite rounded, circle;

        Text gameText, roundText, totalText, totalLabel;
        Text[] rowZone = new Text[3], rowPts = new Text[3];
        Image[] rowMark = new Image[3];

        GameObject[] playerBlock = new GameObject[2];
        Image[] playerBar = new Image[2];
        Text[] playerScore = new Text[2], playerName = new Text[2];

        Image flash; float flashStart = -99f, flashDur = 1f; Color flashColor;

        RectTransform focusFill; Image focusFillImg; Text focusPct, focusTitle;
        Text heartIcon, bpmText; RectTransform[] ecgBars; float[] ecgVals; float ecgTimer;
        float lastPulse = -99f; bool heartEnabled = true;

        Text promptText; RectTransform cooldownFill; GameObject cooldownTrack;
        GameObject infoPanel; Text infoText;
        Text popup; float popupStart = -99f, popupDur = 1f, popupMaxScale = 1.7f;
        GameObject noticePanel; Image noticeBg; Text noticeText; float noticeStart = -99f, noticeDur = 1f; Color noticeColor;
        Canvas canvas; float layoutScale;      // 上次配合文字時的畫布縮放

        // 大字彈出 (分數、BUST、眨！)：字太寬時縮小到放得進畫面
        const int PopupFontSize = 130, PopupMinFontSize = 40;
        const float PopupMaxWidth = 1700f;
        // 訊息 (連線狀態、錯誤說明)：自動換行的小字框
        // 位置 (距畫面上緣)：遊戲中在計分列下方；選單 / 結算畫面時蓋在計分列上 (那時計分列沒用)，
        // 不會壓到「BCI 飛鏢」標題；校正橫條出現時在橫條下方
        const float NoticeMaxTextWidth = 1240f, NoticeY = -132f, NoticeYOverMenu = -20f, NoticeYBelowCalibration = -312f;
        static readonly Color NoticeBg = new Color(0.04f, 0.05f, 0.06f, 0.97f);
        // 左下說明：內容換行變多時往上加高 (不超過左側「本回合」面板)
        const float InfoWidth = 600f, InfoMinHeight = 350f, InfoMaxHeight = 420f;
        const float CricketWidth = 300f;
        GameObject overlay; Text overlayTitle, overlayBody; bool overlayWanted;
        GameObject calibPanel; Text calibTitle, calibBody, calibStatus; RectTransform calibFill;
        // Cricket 計分板 (左上)：每列一個目標，左邊玩家、右邊電腦的標記 (/ → X → Ⓧ)
        GameObject cricketPanel; Text[] cricketHead = new Text[2]; Text[] cricketNum = new Text[CricketState.Count];
        Image[] cricketStrike = new Image[CricketState.Count];
        readonly Image[,,] cricketMark = new Image[2, CricketState.Count, 3];   // [玩家, 目標, 0 /、1 \、2 圓圈]
        GameObject[] cricketColumn = new GameObject[CricketState.Count];
        // 改版：黑板選單時隱藏比賽用的介面；比賽中的「選單」按鈕；校正時的「取消校正」按鈕
        GameObject scoreBarGo, turnPanelGo;
        bool gameHudVisible = true, cricketWanted, infoWanted = true, infoAllowed = true;
        Image menuBtn, menuBtnFill; Text menuBtnText, menuBtnSub;
        Image cancelBtn;
        public Canvas Canvas { get { return canvas; } }
        public Font Font { get { return font; } }
        public RectTransform MenuButtonRect { get { return menuBtn.rectTransform; } }
        public RectTransform CancelButtonRect { get { return cancelBtn.rectTransform; } }
        public bool CalibrationVisible { get { return calibPanel.activeSelf; } }

        // ------------------------------------------------------------ 建立

        public void Build(Font f)
        {
            font = f;
            rounded = ProcMesh.RoundedSprite(64, 14, 0f);
            circle = ProcMesh.RoundedSprite(64, 31, 0f);

            canvas = gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10;
            CanvasScaler scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            Transform root = transform;

            Vector2 TL = new Vector2(0, 1), TR = new Vector2(1, 1), BL = new Vector2(0, 0), BR = new Vector2(1, 0);
            Vector2 ML = new Vector2(0, 0.5f), MR = new Vector2(1, 0.5f), MC = new Vector2(0.5f, 0.5f);
            Vector2 TC = new Vector2(0.5f, 1), BC = new Vector2(0.5f, 0);

            // ---- 全螢幕閃光 (紅心 / 爆鏢)，放最底層 ----
            GameObject fl = new GameObject("Flash", typeof(RectTransform));
            RectTransform frt = (RectTransform)fl.transform;
            frt.SetParent(root, false);
            frt.anchorMin = Vector2.zero; frt.anchorMax = Vector2.one;
            frt.offsetMin = Vector2.zero; frt.offsetMax = Vector2.zero;
            flash = fl.AddComponent<Image>();
            flash.color = new Color(1f, 1f, 1f, 0f);
            flash.raycastTarget = false;

            // ---- 上方中央：計分列 ----
            Image scoreBar = Panel("ScoreBar", root, TC, TC, new Vector2(0, -20), new Vector2(860, 96), PanelColor);
            scoreBarGo = scoreBar.gameObject;
            string[] names = { "玩家", "電腦" };
            for (int p = 0; p < 2; p++)
            {
                bool left = p == 0;
                float sx = left ? 1f : -1f;
                Vector2 side = left ? ML : MR;
                TextAnchor align = left ? TextAnchor.MiddleLeft : TextAnchor.MiddleRight;
                RectTransform blk = MakeRect("P" + p, scoreBar.transform, side, side, Vector2.zero, new Vector2(300, 96));
                playerBlock[p] = blk.gameObject;
                Image dot = Panel("Dot", blk, side, side, new Vector2(sx * 26, 0), new Vector2(18, 18), PlayerColor[p]);
                dot.sprite = circle; dot.type = Image.Type.Simple;
                playerName[p] = Label("Name", blk, side, side, new Vector2(sx * 54, 0), new Vector2(80, 40), names[p], 26, align, Dim, false);
                L.Bind(playerName[p], names[p], p == 0 ? "You" : "CPU");   // 中英文切換
                playerScore[p] = Label("Score", blk, side, side, new Vector2(sx * 134, 0), new Vector2(166, 70), "501", 58, align, Color.white, true);
                Vector2 corner = left ? BL : BR;
                playerBar[p] = Panel("Bar", blk, corner, corner, new Vector2(sx * 22, 9), new Vector2(264, 5), PlayerColor[p]);
                playerBar[p].sprite = null;
            }
            roundText = Label("Round", scoreBar.transform, MC, MC, new Vector2(0, 15), new Vector2(250, 40), "回合 1/15", 30, TextAnchor.MiddleCenter, Color.white, true);
            gameText = Label("Game", scoreBar.transform, MC, MC, new Vector2(0, -23), new Vector2(250, 30), "501", 22, TextAnchor.MiddleCenter, Dim, false);
            Panel("DivL", scoreBar.transform, MC, MC, new Vector2(-132, 0), new Vector2(2, 52), new Color(1f, 1f, 1f, 0.18f)).sprite = null;
            Panel("DivR", scoreBar.transform, MC, MC, new Vector2(132, 0), new Vector2(2, 52), new Color(1f, 1f, 1f, 0.18f)).sprite = null;

            // ---- 左側：本回合三鏢與小計 ----
            Image tp = Panel("Turn", root, ML, ML, new Vector2(24, 60), new Vector2(270, 292), PanelColor);
            turnPanelGo = tp.gameObject;
            L.Bind(Label("Title", tp.transform, TL, TL, new Vector2(22, -12), new Vector2(200, 30), "本回合", 22, TextAnchor.MiddleLeft, Dim, false), "本回合", "This turn");
            for (int i = 0; i < 3; i++)
            {
                RectTransform row = MakeRect("Dart" + (i + 1), tp.transform, TL, TL, new Vector2(0, -54 - i * 58), new Vector2(270, 52));
                rowMark[i] = Panel("Mark", row, ML, ML, new Vector2(9, 0), new Vector2(5, 36), Accent);
                rowMark[i].sprite = null;
                rowMark[i].enabled = false;
                Label("Idx", row, ML, ML, new Vector2(26, 0), new Vector2(26, 40), (i + 1).ToString(), 22, TextAnchor.MiddleLeft, Dim, false);
                rowZone[i] = Label("Zone", row, ML, ML, new Vector2(56, 0), new Vector2(140, 40), "", 25, TextAnchor.MiddleLeft, Color.white, false);
                rowPts[i] = Label("Pts", row, MR, MR, new Vector2(-22, 0), new Vector2(70, 40), "", 28, TextAnchor.MiddleRight, Color.white, true);
            }
            Panel("Line", tp.transform, BC, BC, new Vector2(0, 58), new Vector2(230, 2), new Color(1f, 1f, 1f, 0.2f)).sprite = null;
            totalLabel = Label("TotalLbl", tp.transform, BL, BL, new Vector2(22, 10), new Vector2(100, 40), "小計", 22, TextAnchor.MiddleLeft, Dim, false);
            totalText = Label("Total", tp.transform, BR, BR, new Vector2(-22, 8), new Vector2(150, 44), "0", 34, TextAnchor.MiddleRight, Accent, true);

            BuildCricketBoard(root, TL);

            // ---- 右上：心跳 ----
            Image hp = Panel("Heart", root, TR, TR, new Vector2(-24, -20), new Vector2(340, 96), PanelColor);
            heartIcon = Label("Icon", hp.transform, ML, new Vector2(0.5f, 0.5f), new Vector2(48, 0), new Vector2(80, 80), "♥", 56, TextAnchor.MiddleCenter, new Color(1f, 0.25f, 0.3f), false);
            bpmText = Label("Bpm", hp.transform, ML, ML, new Vector2(90, 12), new Vector2(110, 48), "70", 42, TextAnchor.MiddleLeft, Color.white, true);
            Label("BpmLbl", hp.transform, ML, ML, new Vector2(92, -26), new Vector2(110, 26), "BPM", 20, TextAnchor.MiddleLeft, Dim, false);
            RectTransform strip = MakeRect("Ecg", hp.transform, MR, MR, new Vector2(-16, 0), new Vector2(132, 64));
            int nBars = 33;
            ecgBars = new RectTransform[nBars];
            ecgVals = new float[nBars];
            for (int i = 0; i < nBars; i++)
            {
                Image bar = Panel("b", strip, ML, ML, new Vector2(i * 4f, 0), new Vector2(3, 4), new Color(1f, 0.35f, 0.4f));
                bar.sprite = null;
                ecgBars[i] = bar.rectTransform;
            }

            // ---- 右側：專注度條 ----
            Image fp = Panel("Focus", root, MR, MR, new Vector2(-24, -40), new Vector2(110, 430), PanelColor);
            focusTitle = Label("Title", fp.transform, TC, TC, new Vector2(0, -10), new Vector2(110, 30), "專注度", 24, TextAnchor.MiddleCenter, Color.white, false);
            Image track = Panel("Track", fp.transform, MC, MC, new Vector2(0, -2), new Vector2(42, 320), new Color(0f, 0f, 0f, 0.6f));
            track.sprite = null;
            GameObject fill = new GameObject("Fill", typeof(RectTransform));
            focusFill = (RectTransform)fill.transform;
            focusFill.SetParent(track.transform, false);
            focusFill.anchorMin = new Vector2(0, 0); focusFill.anchorMax = new Vector2(1, 0.5f);
            focusFill.offsetMin = Vector2.zero; focusFill.offsetMax = Vector2.zero;
            focusFillImg = fill.AddComponent<Image>();
            focusFillImg.raycastTarget = false;
            focusPct = Label("Pct", fp.transform, BC, BC, new Vector2(0, 10), new Vector2(110, 30), "50%", 24, TextAnchor.MiddleCenter, Color.white, true);

            // ---- 下方：提示與眨眼冷卻 ----
            promptText = Label("Prompt", root, BC, BC, new Vector2(0, 66), new Vector2(1000, 44), "", 28, TextAnchor.MiddleCenter, Color.white, false);
            AddOutline(promptText, 2f);
            Image ct = Panel("Cooldown", root, BC, BC, new Vector2(0, 44), new Vector2(320, 10), new Color(0f, 0f, 0f, 0.6f));
            ct.sprite = null;
            cooldownTrack = ct.gameObject;
            GameObject cf = new GameObject("Fill", typeof(RectTransform));
            cooldownFill = (RectTransform)cf.transform;
            cooldownFill.SetParent(ct.transform, false);
            cooldownFill.anchorMin = new Vector2(0, 0); cooldownFill.anchorMax = new Vector2(1, 1);
            cooldownFill.offsetMin = Vector2.zero; cooldownFill.offsetMax = Vector2.zero;
            Image cfi = cf.AddComponent<Image>();
            cfi.color = Accent;
            cfi.raycastTarget = false;

            // ---- 左下：操作說明 / 訊號狀態 ----
            Image ip = Panel("Info", root, BL, BL, new Vector2(24, 24), new Vector2(600, 350), PanelColor);
            infoPanel = ip.gameObject;
            infoText = Label("Text", ip.transform, MC, MC, Vector2.zero, new Vector2(564, 322), "", 21, TextAnchor.UpperLeft, Color.white, false);
            infoText.horizontalOverflow = HorizontalWrapMode.Wrap;
            infoText.lineSpacing = 1.15f;

            // ---- 中央：命中分數彈出字 ----
            popup = Label("Popup", root, MC, MC, new Vector2(0, 150), new Vector2(1500, 240), "", 130, TextAnchor.MiddleCenter, Color.white, true);
            AddOutline(popup, 5f);
            popup.gameObject.SetActive(false);

            // ---- 選單 / 結算 ----
            GameObject ov = new GameObject("Overlay", typeof(RectTransform));
            RectTransform ort = (RectTransform)ov.transform;
            ort.SetParent(root, false);
            ort.anchorMin = Vector2.zero; ort.anchorMax = Vector2.one;
            ort.offsetMin = Vector2.zero; ort.offsetMax = Vector2.zero;
            Image oi = ov.AddComponent<Image>();
            oi.color = new Color(0f, 0f, 0f, 0.74f);
            oi.raycastTarget = false;
            overlay = ov;
            overlayTitle = Label("Title", ort, MC, MC, new Vector2(0, 300), new Vector2(1600, 150), "", 100, TextAnchor.MiddleCenter, Color.white, true);
            overlayBody = Label("Body", ort, MC, MC, new Vector2(0, -70), new Vector2(1400, 560), "", 36, TextAnchor.MiddleCenter, Color.white, false);
            overlayBody.lineSpacing = 1.3f;
            overlay.SetActive(false);

            // ---- EEG 個人校正：計分列下方的橫條，不遮住鏢靶 (玩家校正時要看著靶) ----
            Image cp = Panel("Calibration", root, TC, TC, new Vector2(0, -128), new Vector2(1100, 170), new Color(0.04f, 0.05f, 0.06f, 0.94f));
            calibPanel = cp.gameObject;
            calibTitle = Label("Title", cp.transform, TC, TC, new Vector2(0, -10), new Vector2(1000, 48), "", 38, TextAnchor.MiddleCenter, Accent, true);
            calibBody = Label("Body", cp.transform, TC, TC, new Vector2(0, -58), new Vector2(1000, 42), "", 30, TextAnchor.MiddleCenter, Color.white, false);
            Image ctrack = Panel("Track", cp.transform, BC, BC, new Vector2(0, 46), new Vector2(800, 14), new Color(0f, 0f, 0f, 0.6f));
            ctrack.sprite = null;
            GameObject cfill = new GameObject("Fill", typeof(RectTransform));
            calibFill = (RectTransform)cfill.transform;
            calibFill.SetParent(ctrack.transform, false);
            calibFill.anchorMin = Vector2.zero; calibFill.anchorMax = new Vector2(0f, 1f);
            calibFill.offsetMin = Vector2.zero; calibFill.offsetMax = Vector2.zero;
            Image cfillImg = cfill.AddComponent<Image>();
            cfillImg.color = Accent;
            cfillImg.raycastTarget = false;
            calibStatus = Label("Status", cp.transform, BC, BC, new Vector2(0, 8), new Vector2(1000, 34), "", 24, TextAnchor.MiddleCenter, Dim, false);
            calibPanel.SetActive(false);

            // 校正中「取消校正」：EEG 程式在校正時不送眨眼，所以用停留 2 秒取消 (BlinkPointer 的 Hold)
            cancelBtn = Panel("CancelCalibration", root, TC, TC, new Vector2(700, -158), new Vector2(250, 110), new Color(0.35f, 0.08f, 0.08f, 0.92f));
            L.Bind(Label("Text", cancelBtn.transform, MC, MC, new Vector2(0, 12), new Vector2(240, 44), "取消校正", 34, TextAnchor.MiddleCenter, Color.white, true), "取消校正", "Cancel");
            L.Bind(Label("Sub", cancelBtn.transform, MC, MC, new Vector2(0, -28), new Vector2(240, 30), "指標停留 2 秒", 20, TextAnchor.MiddleCenter, Dim, false), "指標停留 2 秒", "hold pointer 2 s");
            cancelBtn.gameObject.SetActive(false);

            // 比賽中「選單」按鈕 (右上、心跳面板下方)：停留 1 秒進入待確認，再眨眼回選單
            menuBtn = Panel("MenuButton", root, TR, TR, new Vector2(-24, -128), new Vector2(210, 100), PanelColor);
            menuBtnText = Label("Text", menuBtn.transform, MC, MC, new Vector2(0, 10), new Vector2(200, 44), "選單", 34, TextAnchor.MiddleCenter, Color.white, true);
            menuBtnSub = Label("Sub", menuBtn.transform, MC, MC, new Vector2(0, -28), new Vector2(200, 28), "指標停留 1 秒", 18, TextAnchor.MiddleCenter, Dim, false);
            menuBtnFill = Panel("Fill", menuBtn.transform, BL, BL, new Vector2(10, 6), new Vector2(0, 5), Accent);
            menuBtnFill.sprite = null;
            menuBtn.gameObject.SetActive(false);

            // ---- 上方：訊息 (連線狀態、錯誤說明)，自動換行，大小依內容調整 ----
            noticeBg = Panel("Notice", root, TC, TC, new Vector2(0, NoticeY), new Vector2(600, 80), NoticeBg);
            noticePanel = noticeBg.gameObject;
            noticeText = Label("Text", noticeBg.transform, MC, MC, Vector2.zero, new Vector2(NoticeMaxTextWidth, 60), "", 32, TextAnchor.MiddleCenter, Color.white, false);
            noticeText.horizontalOverflow = HorizontalWrapMode.Wrap;
            noticeText.lineSpacing = 1.1f;
            noticePanel.SetActive(false);
        }

        /// <summary>左上角的 Cricket 計分板 (在「本回合」面板上方，01 時隱藏)。</summary>
        void BuildCricketBoard(Transform root, Vector2 TL)
        {
            Vector2 TC = new Vector2(0.5f, 1f), MC = new Vector2(0.5f, 0.5f);
            Image cp = Panel("Cricket", root, TL, TL, new Vector2(24, -20), new Vector2(CricketWidth, 290), PanelColor);
            cricketPanel = cp.gameObject;
            string[] names = { "玩家", "電腦" };
            float[] colX = { 62f, 238f };
            for (int p = 0; p < 2; p++)
                cricketHead[p] = L.Bind(Label("Head" + p, cp.transform, TL, MC, new Vector2(colX[p], -27), new Vector2(110, 30), names[p], 22, TextAnchor.MiddleCenter, Dim, true), names[p], p == 0 ? "You" : "CPU");
            Sprite ring = ProcMesh.RoundedSprite(64, 31, 5f);
            for (int t = 0; t < CricketState.Count; t++)
            {
                float y = -60f - t * 33f;
                Image strike = Panel("Strike" + t, cp.transform, TL, MC, new Vector2(CricketWidth * 0.5f, y), new Vector2(84, 3), new Color(1f, 1f, 1f, 0.45f));
                strike.sprite = null;
                strike.enabled = false;
                cricketStrike[t] = strike;
                cricketNum[t] = Label("Num" + t, cp.transform, TL, MC, new Vector2(CricketWidth * 0.5f, y), new Vector2(100, 32),
                    CricketState.TargetName(t), t == CricketState.Bull ? 24 : 28, TextAnchor.MiddleCenter, Color.white, true);
                for (int p = 0; p < 2; p++)
                {
                    RectTransform cell = MakeRect("Marks" + p + "_" + t, cp.transform, TL, MC, new Vector2(colX[p], y), new Vector2(30, 30));
                    if (p == 1) cricketColumn[t] = cell.gameObject;
                    for (int k = 0; k < 2; k++)
                    {
                        Image bar = Panel(k == 0 ? "Slash" : "Back", cell, MC, MC, Vector2.zero, new Vector2(4, 25), PlayerColor[p]);
                        bar.sprite = null;
                        bar.rectTransform.localRotation = Quaternion.Euler(0f, 0f, k == 0 ? -38f : 38f);
                        cricketMark[p, t, k] = bar;
                    }
                    Image circ = Panel("Ring", cell, MC, MC, Vector2.zero, new Vector2(30, 30), PlayerColor[p]);
                    circ.sprite = ring;
                    circ.type = Image.Type.Simple;
                    cricketMark[p, t, 2] = circ;
                }
            }
            cricketPanel.SetActive(false);
        }

        // ------------------------------------------------------------ UI 小工具

        static RectTransform MakeRect(string name, Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = anchor; rt.anchorMax = anchor; rt.pivot = pivot;
            rt.anchoredPosition = pos; rt.sizeDelta = size;
            return rt;
        }

        Image Panel(string name, Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size, Color c)
        {
            Image img = MakeRect(name, parent, anchor, pivot, pos, size).gameObject.AddComponent<Image>();
            img.sprite = rounded;
            img.type = Image.Type.Sliced;
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        Text Label(string name, Transform parent, Vector2 anchor, Vector2 pivot, Vector2 pos, Vector2 size,
            string s, int fontSize, TextAnchor align, Color c, bool bold)
        {
            Text t = MakeRect(name, parent, anchor, pivot, pos, size).gameObject.AddComponent<Text>();
            t.font = font;
            t.fontSize = fontSize;
            t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            t.alignment = align;
            t.color = c;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.supportRichText = true;
            t.text = s;
            return t;
        }

        static void AddOutline(Text t, float d)
        {
            Outline o = t.gameObject.AddComponent<Outline>();
            o.effectColor = new Color(0f, 0f, 0f, 0.9f);
            o.effectDistance = new Vector2(d, -d);
        }

        // ------------------------------------------------------------ 對外介面

        public void SetGameInfo(int startScore, bool doubleOut)
        {
            gameText.text = startScore + " · " + (doubleOut ? L.T("雙倍出", "Double out") : L.T("任意出", "Single out"));
        }

        /// <summary>計分列中央下方的小字 (例如「Cricket · Hard」)。</summary>
        public void SetGameText(string text) { gameText.text = text; }

        public void SetRound(int round, int max) { roundText.text = L.T("回合 ", "Round ") + round + "/" + max; }

        public void SetScores(int[] remaining, int active, bool cpuEnabled)
        {
            SetScores(new[] { remaining[0].ToString(), remaining[1].ToString() }, active, cpuEnabled);
        }

        /// <summary>計分列雙方的大字 (01 = 剩餘分數；Cricket = 分數，單人練習 = 已封閉數)。</summary>
        public void SetScores(string[] values, int active, bool cpuEnabled)
        {
            playerBlock[1].SetActive(cpuEnabled);
            for (int p = 0; p < 2; p++)
            {
                playerScore[p].text = values[p];
                playerBar[p].enabled = p == active;
                playerScore[p].color = p == active ? Color.white : Dim;
                playerName[p].color = p == active ? PlayerColor[p] : Dim;
            }
        }

        public void ClearDartRows()
        {
            for (int i = 0; i < 3; i++)
            {
                rowZone[i].text = ""; rowPts[i].text = ""; rowMark[i].enabled = false;
                rowPts[i].color = Color.white;
            }
            SetTurnTotal("0", false);
        }

        public void SetCurrentRow(int index)
        {
            for (int i = 0; i < 3; i++) rowMark[i].enabled = i == index;
        }

        public void SetDartRow(int index, string zone, string pts, bool bust)
        {
            rowZone[index].text = zone;
            rowPts[index].text = pts;
            rowPts[index].color = bust ? new Color(1f, 0.4f, 0.4f) : Color.white;
        }

        /// <summary>「本回合」面板下方的標題：01 = 小計 (分數)，Cricket = 標記。</summary>
        public void SetTotalLabel(string text) { totalLabel.text = text; }

        /// <summary>顯示 / 隱藏 Cricket 計分板 (twoPlayers = false 時只有玩家一欄)。</summary>
        public void ShowCricket(bool on, bool twoPlayers)
        {
            cricketWanted = on;
            cricketPanel.SetActive(on && gameHudVisible);
            cricketHead[1].gameObject.SetActive(twoPlayers);
            for (int t = 0; t < CricketState.Count; t++) cricketColumn[t].SetActive(twoPlayers);
        }

        /// <summary>依目前的標記更新 Cricket 計分板；死區 (雙方都封閉) 變暗並劃線。</summary>
        public void SetCricket(CricketState s, int active)
        {
            for (int p = 0; p < 2; p++) cricketHead[p].color = p == active ? PlayerColor[p] : Dim;
            for (int t = 0; t < CricketState.Count; t++)
            {
                bool dead = s.Dead(t);
                bool c0 = s.Closed(0, t), c1 = s.players == 2 && s.Closed(1, t);
                cricketNum[t].color = dead ? new Color(1f, 1f, 1f, 0.3f)
                    : c0 && !c1 ? PlayerColor[0] : c1 && !c0 ? PlayerColor[1] : Color.white;
                cricketStrike[t].enabled = dead && s.players == 2;
                for (int p = 0; p < s.players; p++)
                {
                    int m = s.Marks(p, t);
                    Color c = PlayerColor[p];
                    if (dead) c.a = 0.35f;
                    for (int k = 0; k < 3; k++)
                    {
                        cricketMark[p, t, k].enabled = m > k;
                        cricketMark[p, t, k].color = c;
                    }
                }
            }
        }

        /// <summary>本回合小計 (爆鏢時顯示 BUST)。</summary>
        public void SetTurnTotal(string text, bool bust)
        {
            totalText.text = text;
            totalText.color = bust ? new Color(1f, 0.4f, 0.4f) : Accent;
        }

        /// <summary>全螢幕閃一下指定顏色 (顏色的 alpha = 最大不透明度)。</summary>
        public void Flash(Color c, float duration)
        {
            flashColor = c;
            flashStart = Time.unscaledTime;
            flashDur = Mathf.Max(0.05f, duration);
        }

        /// <summary>note：顯示在標題下的小字警示 (例如 EEG 訊號中斷)，null = 不顯示。</summary>
        public void SetFocus(float focus01, bool enabled, string note = null)
        {
            float f = Mathf.Clamp01(focus01);
            focusFill.anchorMax = new Vector2(1f, Mathf.Max(0.01f, f));
            Color c = Color.Lerp(new Color(1f, 0.55f, 0.15f), new Color(0.2f, 0.85f, 1f), f);
            if (!enabled) c = new Color(0.45f, 0.45f, 0.5f);
            focusFillImg.color = c;
            focusPct.text = Mathf.RoundToInt(f * 100f) + "%";
            string title = L.T("專注度", "Focus");
            focusTitle.text = !enabled ? title + "\n<size=17>" + L.T("(未啟用)", "(off)") + "</size>"
                : note != null ? title + "\n<size=17><color=#ffb060>" + note + "</color></size>"
                : title;
            focusTitle.color = enabled ? Color.white : Dim;
        }

        public void SetHeart(float bpm, bool enabled)
        {
            heartEnabled = enabled;
            bpmText.text = Mathf.RoundToInt(bpm).ToString();
            bpmText.color = enabled ? Color.white : Dim;
            heartIcon.color = enabled ? new Color(1f, 0.25f, 0.3f) : new Color(0.5f, 0.5f, 0.55f);
        }

        /// <summary>每次心跳呼叫一次：愛心跳動 + 波形出現尖峰。</summary>
        public void Pulse() { lastPulse = Time.unscaledTime; }

        /// <summary>progress01 = 冷卻進度 (1 = 可發射)。</summary>
        public void SetThrowPrompt(bool visible, float progress01, string text)
        {
            promptText.text = visible ? text : "";
            cooldownTrack.SetActive(visible);
            if (visible) cooldownFill.anchorMax = new Vector2(Mathf.Clamp01(progress01), 1f);
        }

        public void SetInfo(string s)
        {
            if (infoText.text == s) return;
            infoText.text = s;
            LayoutInfo();
        }

        /// <summary>長的狀態 (例如 EEG 找頭戴的說明) 換行後行數變多：面板往上加高，文字不會跑出畫面下緣。</summary>
        void LayoutInfo()
        {
            float h = Mathf.Clamp(LaidOutHeight(infoText) + 28f, InfoMinHeight, InfoMaxHeight);
            ((RectTransform)infoPanel.transform).sizeDelta = new Vector2(InfoWidth, h);
            infoText.rectTransform.sizeDelta = new Vector2(InfoWidth - 36f, h - 28f);
        }

        /// <summary>訊息框配合文字：短訊息用剛好的寬度 (留一點餘量)，放不下一行時固定最大寬度並換行；
        /// 高度依實際排版的行數 (preferredHeight 在文字寬度接近換行邊界時會少算一行)。</summary>
        float NoticeTop()
        {
            if (calibPanel.activeSelf) return NoticeYBelowCalibration;
            return overlay.activeSelf ? NoticeYOverMenu : NoticeY;
        }

        void LayoutNotice()
        {
            noticeText.rectTransform.sizeDelta = new Vector2(NoticeMaxTextWidth, 40f);
            float w = Mathf.Min(NoticeMaxTextWidth, noticeText.preferredWidth + 40f);
            noticeText.rectTransform.sizeDelta = new Vector2(w, 40f);
            float h = LaidOutHeight(noticeText);
            noticeText.rectTransform.sizeDelta = new Vector2(w, h);
            noticeBg.rectTransform.sizeDelta = new Vector2(w + 64f, h + 30f);
        }

        public void ToggleInfo()
        {
            // 黑板畫面預設隱藏；按 H 時在目前畫面切換
            if (!infoAllowed) { infoAllowed = true; infoWanted = true; }
            else infoWanted = !infoWanted;
            ApplyVisibility();
        }

        /// <summary>黑板選單時 false：比賽用的介面 (計分列、本回合、Cricket 計分板、左下說明) 先隱藏。</summary>
        public void SetGameHudVisible(bool on)
        {
            gameHudVisible = on;
            infoAllowed = on;
            ApplyVisibility();
        }

        void ApplyVisibility()
        {
            scoreBarGo.SetActive(gameHudVisible);
            turnPanelGo.SetActive(gameHudVisible);
            cricketPanel.SetActive(gameHudVisible && cricketWanted);
            infoPanel.SetActive(infoAllowed && infoWanted);
        }

        /// <summary>比賽中的「選單」按鈕：progress = 停留進度 (0～1)，pending = 待確認 (眨眼回選單)。</summary>
        public void SetMenuButton(bool visible, float progress, bool pending)
        {
            if (menuBtn.gameObject.activeSelf != visible) menuBtn.gameObject.SetActive(visible);
            if (!visible) return;
            menuBtn.color = pending ? new Color(0.85f, 0.55f, 0.1f, 0.95f) : PanelColor;
            menuBtnText.text = pending ? L.T("回選單？", "Menu?") : L.T("選單", "Menu");
            menuBtnSub.text = pending ? L.T("眨眼回選單，移開取消", "blink: menu · move: cancel") : L.T("指標停留 1 秒", "hold pointer 1 s");
            menuBtnSub.color = pending ? Color.white : Dim;
            menuBtnFill.rectTransform.sizeDelta = new Vector2(190f * Mathf.Clamp01(pending ? 1f : progress), 5f);
        }

        /// <summary>文字實際排版後 (換行之後) 從第一行頂端到最後一行底部的高度，畫布單位。
        /// 用實際的行資訊，而不是 preferredHeight 的估算。</summary>
        static float LaidOutHeight(Text t)
        {
            if (!t.isActiveAndEnabled) return t.preferredHeight;
            Canvas.ForceUpdateCanvases();
            TextGenerator g = t.cachedTextGenerator;
            if (g.lineCount == 0) return t.preferredHeight;
            UILineInfo first = g.lines[0], last = g.lines[g.lineCount - 1];
            return (first.topY - (last.topY - last.height)) / t.pixelsPerUnit;
        }

        /// <summary>大字彈出：分數、BUST、回合、眨！等短字。字太寬時縮小到放得進畫面。
        /// 連線狀態、錯誤說明等較長的訊息請用 Notice()。</summary>
        public void Popup(string text, Color c, float duration)
        {
            popup.transform.SetAsLastSibling();   // 蓋在選單 / 結算畫面之上
            popup.text = text;
            popup.fontSize = PopupFontSize;
            float width = popup.preferredWidth;
            if (width > PopupMaxWidth)
                popup.fontSize = Mathf.Max(PopupMinFontSize, Mathf.FloorToInt(PopupFontSize * PopupMaxWidth / width));
            // 進場時放大 (最多 1.7 倍)，但放大後也不超出畫面寬度
            popupMaxScale = Mathf.Clamp(1880f / Mathf.Max(1f, popup.preferredWidth), 1f, 1.7f);
            popup.color = c;
            popupStart = Time.unscaledTime;
            popupDur = duration;
            popup.gameObject.SetActive(true);
        }

        /// <summary>
        /// 訊息：連線狀態、錯誤說明等較長的文字。小字、自動換行，顯示在畫面上方的框內
        /// (校正橫條出現時移到橫條下方)。顯示時間至少 duration，字多時自動加長。
        /// </summary>
        public void Notice(string text, Color c, float duration)
        {
            noticeText.text = text;
            noticeColor = c;
            noticeText.color = c;
            noticePanel.transform.SetAsLastSibling();
            noticePanel.SetActive(true);
            LayoutNotice();
            noticeBg.rectTransform.anchoredPosition = new Vector2(0f, NoticeTop());
            noticeStart = Time.unscaledTime;
            noticeDur = Mathf.Max(duration, 1.5f + 0.08f * text.Length);
        }

        public void ShowOverlay(string title, string body)
        {
            overlayWanted = true;
            overlay.SetActive(!calibPanel.activeSelf);
            overlayTitle.text = title;
            overlayBody.text = body;
        }

        public void HideOverlay() { overlayWanted = false; overlay.SetActive(false); }

        /// <summary>EEG 個人校正橫條；校正時暫時隱藏選單 / 結算畫面，讓玩家看得到鏢靶。
        /// progress01 = 本階段錄製進度。</summary>
        public void ShowCalibration(string title, string body, float progress01, string status)
        {
            calibPanel.SetActive(true);
            cancelBtn.gameObject.SetActive(true);
            overlay.SetActive(false);
            calibTitle.text = title;
            calibBody.text = body;
            calibStatus.text = status;
            calibFill.anchorMax = new Vector2(Mathf.Clamp01(progress01), 1f);
        }

        public void HideCalibration()
        {
            if (!calibPanel.activeSelf) return;
            calibPanel.SetActive(false);
            cancelBtn.gameObject.SetActive(false);
            overlay.SetActive(overlayWanted);
        }

        // ------------------------------------------------------------ 動畫

        void Update()
        {
            if (popup == null) return;

            // 彈出字：放大進場 → 停留 → 淡出
            if (popup.gameObject.activeSelf)
            {
                float t = Time.unscaledTime - popupStart;
                if (t >= popupDur) popup.gameObject.SetActive(false);
                else
                {
                    float s = 1f + (popupMaxScale - 1f) * Mathf.Clamp01(1f - t / 0.14f);
                    popup.rectTransform.localScale = new Vector3(s, s, 1f);
                    Color c = popup.color;
                    c.a = Mathf.Clamp01((popupDur - t) / 0.25f);
                    popup.color = c;
                }
            }

            // 畫布縮放改變 (例如視窗大小改變、切換 Play Maximized)：字的像素大小跟著變，
            // 換行位置可能不同，重新配合文字
            float scale = canvas.scaleFactor;
            if (!Mathf.Approximately(scale, layoutScale))
            {
                layoutScale = scale;
                LayoutInfo();
                if (noticePanel.activeSelf) LayoutNotice();
            }

            // 訊息框：淡入 → 停留 → 淡出；校正橫條出現時移到橫條下方
            if (noticePanel.activeSelf)
            {
                float t = Time.unscaledTime - noticeStart;
                if (t >= noticeDur) noticePanel.SetActive(false);
                else
                {
                    float a = Mathf.Clamp01(t / 0.12f) * Mathf.Clamp01((noticeDur - t) / 0.3f);
                    Color c = noticeColor;
                    c.a *= a;
                    noticeText.color = c;
                    noticeBg.color = new Color(NoticeBg.r, NoticeBg.g, NoticeBg.b, NoticeBg.a * a);
                    noticeBg.rectTransform.anchoredPosition = new Vector2(0f, NoticeTop());
                }
            }

            // 全螢幕閃光淡出
            float ft = (Time.unscaledTime - flashStart) / flashDur;
            Color fc = flashColor;
            fc.a = ft < 1f ? flashColor.a * (1f - ft) * (1f - ft) : 0f;
            flash.color = fc;

            // 愛心跳動
            float tp = Time.unscaledTime - lastPulse;
            float hs = 1f + 0.5f * Mathf.Exp(-tp * 9f);
            heartIcon.rectTransform.localScale = new Vector3(hs, hs, 1f);

            // 心跳波形：固定取樣間隔往左捲動
            ecgTimer += Time.unscaledDeltaTime;
            while (ecgTimer >= 0.035f)
            {
                ecgTimer -= 0.035f;
                for (int i = 0; i < ecgVals.Length - 1; i++) ecgVals[i] = ecgVals[i + 1];
                ecgVals[ecgVals.Length - 1] = Mathf.Exp(-tp * 16f);
            }
            for (int i = 0; i < ecgBars.Length; i++)
            {
                float h = 4f + ecgVals[i] * (heartEnabled ? 56f : 20f);
                ecgBars[i].sizeDelta = new Vector2(3f, h);
            }
        }
    }
}
