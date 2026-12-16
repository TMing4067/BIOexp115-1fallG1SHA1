// 全遊戲共用的「指標 + 眨眼」選取。
//   指標：遊戲現有的瞄準輸入 (BioSignalHub.GazeViewport：手部追蹤，沒連上時是滑鼠)，不另外讀滑鼠。
//         手部追蹤時以畫面中心放大 (handReachGain)：手能舒服移動的範圍大約只有鏢靶那麼大，也要指得到選單與角落的按鈕。
//         黑板：從攝影機經指標射出一條線，與黑板平面求交點，只用交點判定命中。
//         螢幕上的按鈕 (結算、選單按鈕、取消校正)：直接用螢幕座標。
//   規則 (防誤觸)：
//     1. 指標停在同一項目上 dwell 秒 (預設 0.25) 才「待選」，顯示「眨眼選擇」與填滿的環。
//     2. 待選時收到眨眼才選取。
//     3. 選取後 selectLockout 秒 (1.0) 內忽略眨眼。
//     4. 畫面 / 視角轉換開始後 transitionLockout 秒 (0.8) 內，以及轉換進行中，忽略眨眼。
//     5. 沒有待選項目時，眨眼不做任何事 (由 ConsumeAllBlinks 決定是否把眨眼留給射鏢)。
//   另有長按型 (Hold：停留時間到就觸發，不用眨眼；校正中 EEG 程式不送眨眼) 與
//   確認型 (Confirm：停留 1 秒進入「待確認」，再眨眼才觸發；比賽中的「選單」按鈕)。
using System;
using System.Collections.Generic;
using UnityEngine;

namespace BciDarts
{
    public enum PointerSurface { None, Board, Screen }
    public enum TargetKind { Blink, Hold, Confirm }

    public class PointerTarget
    {
        public RectTransform rect;
        public PointerSurface surface = PointerSurface.Screen;
        public TargetKind kind = TargetKind.Blink;
        /// <summary>Blink：待選所需停留時間；Hold：觸發所需時間；Confirm：進入待確認所需時間。</summary>
        public float dwell = 0.25f;
        /// <summary>命中範圍向外擴大 (rect 的本地單位)。</summary>
        public float padding;
        public Func<bool> enabled;
        public Action onSelect;
        /// <summary>待選時指尖旁的小字；null = 「眨眼選擇」(依目前語言)。</summary>
        public Func<string> hint;
        /// <summary>任意資料 (例如黑板按鈕)，讓繪製的一方知道哪個項目被指到。</summary>
        public object tag;

        public bool Enabled { get { return rect != null && rect.gameObject.activeInHierarchy && (enabled == null || enabled()); } }
    }

    public class BlinkPointer : MonoBehaviour
    {
        [Tooltip("指標平滑時間 (秒)：吸收手部追蹤的抖動")]
        public float smoothTime = 0.06f;
        [Tooltip("選取後忽略眨眼的時間 (秒)")]
        public float selectLockout = 1.0f;
        [Tooltip("畫面 / 視角轉換開始後忽略眨眼的時間 (秒)")]
        public float transitionLockout = 0.8f;
        [Tooltip("手部追蹤時，黑板選單上指標的放大倍率 (以畫面中心為準，x / y)：手只要在鏢靶那麼大的範圍內移動就能指到每個項目。1 = 不放大 (滑鼠不放大)")]
        public Vector2 handReachGain = new Vector2(1.7f, 1.2f);
        [Tooltip("手部追蹤時，螢幕按鈕 (比賽中的「選單」、報告、取消校正) 的放大倍率：「選單」在右上角，需要放大較多")]
        public Vector2 handReachGainScreen = new Vector2(2.3f, 1.25f);
        [Tooltip("手部追蹤時的指標平滑時間 (秒)：放大後手的抖動也會放大，平滑多一點")]
        public float handSmoothTime = 0.1f;

        public BioSignalHub hub;
        public Camera cam;
        public HandCursor boardCursor, screenCursor;
        public RectTransform boardCanvas, screenCanvas;

        /// <summary>目前使用的介面：黑板 / 螢幕按鈕 / 無 (轉場、慢動作)。</summary>
        public PointerSurface surface = PointerSurface.None;
        /// <summary>true：這個畫面上的眨眼一律由指標處理 (選單、報告、校正)；false：沒有待確認時眨眼留給射鏢。</summary>
        public bool consumeAllBlinks;
        /// <summary>螢幕游標只在待確認時顯示 (瞄準中，平常是準心)。</summary>
        public bool screenCursorOnlyWhenPending;
        /// <summary>外部要求暫停 (慢動作)：游標隱藏、眨眼無效。</summary>
        public bool blocked;
        /// <summary>手部追蹤連線中但未偵測到手。</summary>
        public bool handLost;
        /// <summary>指標來自手部追蹤 (套用 handReachGain)。</summary>
        public bool handInput;
        /// <summary>比賽中由遊戲決定指標位置 (鏢靶上 1:1、外面放大，和準心是同一個指標)；null = 用 handReachGain。</summary>
        public Func<Vector2, Vector2> reachOverride;
        /// <summary>瞄準中指標離開鏢靶：準心換成手 (不必等待確認)。</summary>
        public bool screenCursorForced;
        /// <summary>手在鏢靶外、沒指著按鈕時的提示。</summary>
        public Func<string> forcedHint;

        public event Action<PointerTarget> Selected;

        readonly List<PointerTarget> targets = new List<PointerTarget>();
        PointerTarget hovered;
        float hoverTime;
        Vector2 smoothVp = new Vector2(0.5f, 0.5f);
        float selectLockUntil = -99f, transitionStart = -99f;
        bool transitionActive;
        PointerTarget popTarget;
        float popStart = -99f;

        public PointerTarget Hovered { get { return hovered; } }
        /// <summary>指著的項目目前眨眼就會觸發 (待選 / 待確認)。</summary>
        public bool Armed { get { return hovered != null && hovered.kind != TargetKind.Hold && hoverTime >= hovered.dwell; } }
        public bool ConfirmPending { get { return Armed && hovered.kind == TargetKind.Confirm; } }
        /// <summary>現在眨眼會被忽略 (選取後、轉場中)。</summary>
        public bool Locked
        {
            get
            {
                float now = Time.unscaledTime;
                return blocked || transitionActive || now < transitionStart + transitionLockout || now < selectLockUntil;
            }
        }
        /// <summary>指標在黑板上的世界座標交點 (測試與除錯用)。</summary>
        public Vector3 BoardHit { get; private set; }
        public bool BoardHitValid { get; private set; }

        public PointerTarget Add(PointerTarget t) { targets.Add(t); return t; }

        /// <summary>畫面或視角轉換開始：之後 transitionLockout 秒內忽略眨眼。</summary>
        public void BeginTransition()
        {
            transitionActive = true;
            transitionStart = Time.unscaledTime;
            ResetHover();
        }

        public void EndTransition() { transitionActive = false; }

        /// <summary>換頁、出現新畫面等 (沒有鏡頭移動的轉換)。</summary>
        public void NotifyScreenChange()
        {
            transitionStart = Time.unscaledTime;
            ResetHover();
        }

        void ResetHover() { hovered = null; hoverTime = 0f; }

        /// <summary>
        /// 由遊戲的眨眼事件呼叫 (唯一入口，避免同一次眨眼同時選取又射鏢)。
        /// 回傳 true = 眨眼已由指標處理 (選取或被忽略)，遊戲不要再拿去射鏢。
        /// </summary>
        public bool HandleBlink()
        {
            if (surface == PointerSurface.None) return blocked;
            if (Locked) return consumeAllBlinks || Armed;
            if (Armed)
            {
                Select(hovered);
                return true;
            }
            return consumeAllBlinks;
        }

        void Select(PointerTarget t)
        {
            selectLockUntil = Time.unscaledTime + selectLockout;
            popTarget = t;
            popStart = Time.unscaledTime;
            HandCursor c = t.surface == PointerSurface.Board ? boardCursor : screenCursor;
            if (c != null) c.Click();
            ResetHover();
            if (Selected != null) Selected(t);
            if (t.onSelect != null) t.onSelect();
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            Vector2 vp = hub != null ? hub.GazeViewport : new Vector2(0.5f, 0.5f);
            if (reachOverride != null) vp = reachOverride(vp);
            else if (handInput) vp = HandReach(vp, surface);
            float st = handInput ? handSmoothTime : smoothTime;
            smoothVp = Vector2.Lerp(smoothVp, vp, 1f - Mathf.Exp(-dt / Mathf.Max(0.001f, st)));

            PointerTarget over = null;
            BoardHitValid = false;
            Vector2 boardLocal = Vector2.zero;
            Vector2 screenPt = ScreenPoint(screenCanvas);
            if (surface == PointerSurface.Board && boardCanvas != null && cam != null)
            {
                Ray ray = cam.ViewportPointToRay(new Vector3(smoothVp.x, smoothVp.y, 0f));
                Plane plane = new Plane(boardCanvas.forward, boardCanvas.position);
                float enter;
                if (plane.Raycast(ray, out enter))
                {
                    BoardHit = ray.GetPoint(enter);
                    BoardHitValid = true;
                    boardLocal = boardCanvas.InverseTransformPoint(BoardHit);
                    over = Find(PointerSurface.Board, BoardHit, Vector2.zero);
                }
            }
            else if (surface == PointerSurface.Screen)
                over = Find(PointerSurface.Screen, Vector3.zero, Vector2.zero);
            if (handLost) over = null;   // 沒偵測到手：游標停在最後位置，不選取

            if (over != hovered) { hovered = over; hoverTime = 0f; }
            if (hovered != null && !Locked) hoverTime += dt;
            if (hovered != null && hovered.kind == TargetKind.Hold && hoverTime >= hovered.dwell && !Locked)
                Select(hovered);

            UpdateCursors(boardLocal, screenPt);
            UpdatePop();
        }

        /// <summary>手的位置 (viewport) → 指標位置：以畫面中心放大 handReachGain 倍，超出畫面的部分停在邊緣。</summary>
        public Vector2 HandReach(Vector2 vp, PointerSurface s)
        {
            Vector2 g = s == PointerSurface.Board ? handReachGain : handReachGainScreen;
            return new Vector2(Mathf.Clamp01(0.5f + (vp.x - 0.5f) * Mathf.Max(1f, g.x)),
                               Mathf.Clamp01(0.5f + (vp.y - 0.5f) * Mathf.Max(1f, g.y)));
        }

        PointerTarget Find(PointerSurface s, Vector3 world, Vector2 screenPt)
        {
            for (int i = targets.Count - 1; i >= 0; i--)
            {
                PointerTarget t = targets[i];
                if (t.surface != s || !t.Enabled) continue;
                Vector2 local;
                if (s == PointerSurface.Board) local = t.rect.InverseTransformPoint(world);
                else
                {
                    // 每個按鈕用自己畫布的攝影機與像素大小換算 (Overlay = 螢幕)
                    Canvas cv = t.rect.GetComponentInParent<Canvas>();
                    Camera uc = UiCamera(cv);
                    if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(t.rect, ScreenPoint(cv), uc, out local)) continue;
                }
                Rect r = t.rect.rect;
                r.xMin -= t.padding; r.xMax += t.padding; r.yMin -= t.padding; r.yMax += t.padding;
                if (r.Contains(local)) return t;
            }
            return null;
        }

        static Camera UiCamera(Canvas cv)
        {
            if (cv == null) return null;
            cv = cv.rootCanvas;
            return cv.renderMode == RenderMode.ScreenSpaceOverlay ? null : cv.worldCamera;
        }

        /// <summary>指標 (viewport 0～1) 在某個畫布上的螢幕像素座標。</summary>
        Vector2 ScreenPoint(Component canvasOrChild)
        {
            Canvas cv = canvasOrChild != null ? canvasOrChild.GetComponentInParent<Canvas>() : null;
            Camera uc = UiCamera(cv);
            float w = uc != null ? uc.pixelWidth : Screen.width, h = uc != null ? uc.pixelHeight : Screen.height;
            return new Vector2(smoothVp.x * w, smoothVp.y * h);
        }

        /// <summary>指著的項目的進度：待選 / 長按 / 待確認的填滿比例。</summary>
        public float Progress
        {
            get { return hovered == null || Locked ? 0f : Mathf.Clamp01(hoverTime / Mathf.Max(0.01f, hovered.dwell)); }
        }

        void UpdateCursors(Vector2 boardLocal, Vector2 screenPt)
        {
            bool board = surface == PointerSurface.Board && BoardHitValid && !blocked && !transitionActive;
            bool screen = surface == PointerSurface.Screen && !blocked && !transitionActive &&
                          (!screenCursorOnlyWhenPending || ConfirmPending || screenCursorForced);
            string hint = hovered != null && Armed ? (hovered.hint != null ? hovered.hint() : L.T("眨眼選擇", "Blink to select")) : null;
            if (hint == null && hovered == null && screenCursorForced && forcedHint != null) hint = forcedHint();
            if (boardCursor != null)
            {
                boardCursor.SetVisible(board);
                if (board)
                {
                    boardCursor.Rect.anchoredPosition = boardLocal;
                    boardCursor.SetLabelLeft(boardLocal.x > boardCanvas.rect.width * 0.5f - 320f);
                    boardCursor.Rect.SetAsLastSibling();
                    boardCursor.SetState(Progress, hint, handLost);
                }
            }
            if (screenCursor != null)
            {
                screenCursor.SetVisible(screen);
                if (screen)
                {
                    Vector2 local;
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(screenCanvas, screenPt, UiCamera(screenCanvas.GetComponentInParent<Canvas>()), out local);
                    screenCursor.Rect.anchoredPosition = local;
                    screenCursor.SetLabelLeft(local.x > screenCanvas.rect.width * 0.5f - 320f);
                    string h = hovered != null && hovered.kind == TargetKind.Hold && !Locked ? L.T("停留 " + Mathf.CeilToInt(Mathf.Max(0f, hovered.dwell - hoverTime)) + " 秒取消", "Hold " + Mathf.CeilToInt(Mathf.Max(0f, hovered.dwell - hoverTime)) + " s to cancel") : hint;
                    screenCursor.SetState(Progress, h, handLost);
                }
            }
        }

        /// <summary>選取時項目短暫放大再回復。</summary>
        void UpdatePop()
        {
            if (popTarget == null || popTarget.rect == null) return;
            float t = (Time.unscaledTime - popStart) / 0.28f;
            float s = t < 1f ? 1f + 0.12f * Mathf.Sin(Mathf.PI * t) : 1f;
            popTarget.rect.localScale = new Vector3(s, s, 1f);
            if (t >= 1f) popTarget = null;
        }
    }
}
