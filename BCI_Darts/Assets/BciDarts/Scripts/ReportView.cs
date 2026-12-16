// 賽後報告畫面 (結算)：在瞄準視角上顯示，分三頁，用「指標 + 眨眼」按鈕切換。
//   1. 總覽：勝負、回合數、該模式的主要成績、玩家各鏢的平均專注度與平均 BPM、最高與最低 BPM、訊號來源、一句總結。
//   2. 曲線：整場的專注度與心率曲線 (共用時間軸)，玩家每一鏢的射出時間畫直線並標出結果。
//   3. 落點圖：迷你靶面上標出玩家所有落點，顏色 = 射出時的專注度 (低 = 橘、高 = 青)。
//   曲線與靶面用 StrokeGraphic (自訂 Graphic 的網格) 繪製。模擬訊號會明確標示「模擬」。
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BciDarts
{
    public class ReportView : MonoBehaviour
    {
        static readonly Color PanelColor = new Color(0.035f, 0.04f, 0.05f, 0.96f);
        static readonly Color Accent = new Color(0.25f, 0.88f, 1f);
        static readonly Color Dim = new Color(1f, 1f, 1f, 0.6f);
        static readonly Color LowFocus = new Color(1f, 0.55f, 0.15f);
        static readonly Color HighFocus = new Color(0.25f, 0.95f, 1f);
        static readonly Color SimColor = new Color(1f, 0.62f, 0.25f);
        const int Pages = 3;

        public BlinkPointer pointer;
        public RectTransform ReplayButton { get; private set; }
        public RectTransform MenuButton { get; private set; }
        public RectTransform NextButton { get; private set; }
        public bool Visible { get { return root != null && root.activeSelf; } }
        public int Page { get; private set; }

        Font font;
        Sprite rounded;
        GameObject root;
        Text title, subtitle, simBadge, pageText, pathText, keysText;
        GameObject[] pages = new GameObject[Pages];
        Text overviewLeft, overviewRight, sentence;
        StrokeGraphic plot, board;
        RectTransform plotArea, boardArea;
        readonly List<GameObject> dynamicLabels = new List<GameObject>();
        Image[] buttonImgs = new Image[3];

        public static ReportView Build(Transform canvas, Font f)
        {
            GameObject go = new GameObject("Report", typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(canvas, false);
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            ReportView r = go.AddComponent<ReportView>();
            r.font = f;
            r.rounded = ProcMesh.RoundedSprite(64, 14, 0f);
            r.root = go;
            r.BuildLayout(rt);
            go.SetActive(false);
            return r;
        }

        // ------------------------------------------------------------ 版面

        RectTransform Rect(string name, Transform parent, Vector2 pos, Vector2 size)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        Image Panel(string name, Transform parent, Vector2 pos, Vector2 size, Color c)
        {
            Image img = Rect(name, parent, pos, size).gameObject.AddComponent<Image>();
            img.sprite = rounded;
            img.type = Image.Type.Sliced;
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        Text Label(string name, Transform parent, Vector2 pos, Vector2 size, int fontSize, Color c, TextAnchor a, bool bold = false)
        {
            Text t = Rect(name, parent, pos, size).gameObject.AddComponent<Text>();
            t.font = font;
            t.fontSize = fontSize;
            t.color = c;
            t.alignment = a;
            t.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.supportRichText = true;
            t.raycastTarget = false;
            return t;
        }

        void BuildLayout(RectTransform rt)
        {
            Image dim = Panel("Dim", rt, Vector2.zero, new Vector2(4000, 3000), new Color(0f, 0f, 0f, 0.55f));
            dim.sprite = null;
            Image p = Panel("Panel", rt, Vector2.zero, new Vector2(1600, 930), PanelColor);
            Transform pt = p.transform;
            title = Label("Title", pt, new Vector2(-150, 400), new Vector2(1200, 80), 60, Color.white, TextAnchor.MiddleLeft, true);
            subtitle = Label("Sub", pt, new Vector2(-150, 345), new Vector2(1200, 40), 26, Dim, TextAnchor.MiddleLeft);
            simBadge = Label("Sim", pt, new Vector2(470, 400), new Vector2(560, 80), 24, SimColor, TextAnchor.MiddleRight, true);
            pageText = Label("Page", pt, new Vector2(560, 345), new Vector2(400, 40), 26, Dim, TextAnchor.MiddleRight);

            // 第 1 頁：總覽
            RectTransform p1 = Rect("Overview", pt, new Vector2(0, 20), new Vector2(1500, 600));
            pages[0] = p1.gameObject;
            overviewLeft = Label("Left", p1, new Vector2(-380, 60), new Vector2(700, 440), 32, Color.white, TextAnchor.UpperLeft);
            overviewLeft.lineSpacing = 1.25f;
            overviewRight = Label("Right", p1, new Vector2(380, 60), new Vector2(700, 440), 32, Color.white, TextAnchor.UpperLeft);
            overviewRight.lineSpacing = 1.25f;
            Image sb = Panel("SentenceBg", p1, new Vector2(0, -235), new Vector2(1460, 120), new Color(1f, 0.85f, 0.35f, 0.1f));
            sentence = Label("Sentence", sb.transform, Vector2.zero, new Vector2(1400, 110), 34, new Color(1f, 0.88f, 0.45f), TextAnchor.MiddleCenter);

            // 第 2 頁：曲線
            plotArea = Rect("Curves", pt, new Vector2(30, 10), new Vector2(1380, 560));
            pages[1] = plotArea.gameObject;
            plot = StrokeGraphic.Create("Plot", plotArea);

            // 第 3 頁：落點圖
            boardArea = Rect("Landing", pt, new Vector2(0, 10), new Vector2(1500, 600));
            pages[2] = boardArea.gameObject;
            board = StrokeGraphic.Create("Board", boardArea);

            // 按鈕 (高度 110 ≈ 畫面高度的 10%)
            string[] names = { "再來一局", "回選單", "下一頁" };
            string[] namesEn = { "Play again", "Menu", "Next page" };
            float[] xs = { -400f, 0f, 400f };
            RectTransform[] btns = new RectTransform[3];
            for (int i = 0; i < 3; i++)
            {
                Image b = Panel("Btn" + i, pt, new Vector2(xs[i], -345), new Vector2(330, 110), new Color(1f, 1f, 1f, 0.1f));
                buttonImgs[i] = b;
                L.Bind(Label("Text", b.transform, Vector2.zero, new Vector2(330, 110), 40, Color.white, TextAnchor.MiddleCenter, true), names[i], namesEn[i]);
                btns[i] = b.rectTransform;
            }
            ReplayButton = btns[0]; MenuButton = btns[1]; NextButton = btns[2];
            pathText = Label("Path", pt, new Vector2(-300, -432), new Vector2(980, 40), 20, Dim, TextAnchor.MiddleLeft);
            keysText = Label("Keys", pt, new Vector2(500, -432), new Vector2(560, 40), 20, Dim, TextAnchor.MiddleRight);
            L.Bind(keysText, "鍵盤：[N] 再來一局　[Enter] 回選單　[Tab] 下一頁", "Keys: [N] play again  [Enter] menu  [Tab] next page");
        }

        // ------------------------------------------------------------ 內容

        public void Show(string heading, string sub, MatchRecorder rec, MatchSummary sum, string scoreUnit, string pathLine)
        {
            root.SetActive(true);
            root.transform.SetAsLastSibling();
            title.text = heading;
            subtitle.text = sub;
            List<string> sims = new List<string>();
            if (sum.focusSimulated) sims.Add(L.T("專注度", "focus"));
            if (sum.heartSimulated) sims.Add(L.T("心跳", "heartbeat"));
            simBadge.text = sims.Count > 0
                ? L.T("⚠ 模擬訊號：" + string.Join("、", sims.ToArray()) + "（非真實生理資料）",
                      "⚠ Simulated " + string.Join(" & ", sims.ToArray()) + " (not real data)")
                : "";
            pathText.text = pathLine;
            FillOverview(rec, sum, scoreUnit);
            FillCurves(rec, sum);
            FillLanding(rec);
            SetPage(0);
        }

        public void Hide() { root.SetActive(false); }

        public void NextPage() { SetPage((Page + 1) % Pages); }

        void SetPage(int i)
        {
            Page = i;
            for (int k = 0; k < Pages; k++) pages[k].SetActive(k == i);
            string[] names = L.En ? new[] { "Overview", "Curves", "Landing map" } : new[] { "總覽", "曲線", "落點圖" };
            pageText.text = (i + 1) + " / " + Pages + "　" + names[i];
        }

        static string Sim(bool sim) { return sim ? "　<color=#ffa040>" + L.T("模擬", "simulated") + "</color>" : ""; }

        void FillOverview(MatchRecorder rec, MatchSummary s, string unit)
        {
            if (L.En)
                overviewLeft.text =
                    "<b>Result</b>  " + s.result + "\n" +
                    "<b>Rounds</b>  " + s.rounds + "\n" +
                    "<b>Score</b>  " + s.mainResult.Replace("，", "\n          ") + "\n" +
                    "<b>Match time</b>  " + Mathf.RoundToInt(s.durationSeconds) + " s\n" +
                    "<size=24><color=#9aa3ad>Focus source: " + s.focusSource + "\nHeart source: " + s.heartSource +
                    "\nAim: " + s.aimSource + "  Blink: " + s.blinkSource + "</color></size>";
            else
            overviewLeft.text =
                "<b>結果</b>　" + s.result + "\n" +
                "<b>回合數</b>　" + s.rounds + "\n" +
                "<b>成績</b>　" + s.mainResult.Replace("，", "\n　　　") + "\n" +
                "<b>比賽時間</b>　" + Mathf.RoundToInt(s.durationSeconds) + " 秒\n" +
                "<size=24><color=#9aa3ad>專注度來源：" + s.focusSource + "\n心跳來源：" + s.heartSource +
                "\n瞄準：" + s.aimSource + "　眨眼：" + s.blinkSource + "</color></size>";
            string focus = s.playerAvgFocus >= 0f ? Mathf.RoundToInt(s.playerAvgFocus * 100f) + "%" : "—";
            string bpm = s.playerAvgBpm >= 0f ? s.playerAvgBpm.ToString("0") + " BPM" : "—";
            string range = s.minBpm >= 0f ? s.minBpm.ToString("0") + " / " + s.maxBpm.ToString("0") + " BPM" : "—";
            if (L.En)
                overviewRight.text =
                    "<b>You threw " + s.playerDarts + " darts</b>\n" +
                    "Avg focus at release  " + focus + Sim(s.focusSimulated) + "\n" +
                    "Avg heart rate at release  " + bpm + Sim(s.heartSimulated) + "\n" +
                    "Min / max heart rate  " + range + Sim(s.heartSimulated) + "\n" +
                    "<size=24><color=#9aa3ad>Focus is the value the game uses (after the curve); recorded every 0.1 s, " + s.samples + " samples, " + s.beats + " heartbeats</color></size>";
            else
            overviewRight.text =
                "<b>玩家共 " + s.playerDarts + " 鏢</b>\n" +
                "射出時平均專注度　" + focus + Sim(s.focusSimulated) + "\n" +
                "射出時平均心率　" + bpm + Sim(s.heartSimulated) + "\n" +
                "整場最低 / 最高心率　" + range + Sim(s.heartSimulated) + "\n" +
                "<size=24><color=#9aa3ad>專注度為遊戲使用的值（經曲線調整）；記錄每 0.1 秒一筆，共 " + s.samples + " 筆，心跳 " + s.beats + " 次</color></size>";
            sentence.text = s.sentence;
        }

        void ClearLabels()
        {
            foreach (GameObject g in dynamicLabels) if (g != null) Destroy(g);
            dynamicLabels.Clear();
        }

        Text DynLabel(Transform parent, Vector2 pos, string s, int size, Color c, TextAnchor a, float width = 160f)
        {
            Text t = Label("L", parent, pos, new Vector2(width, size * 1.6f), size, c, a);
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.text = s;
            dynamicLabels.Add(t.gameObject);
            return t;
        }

        void FillCurves(MatchRecorder rec, MatchSummary s)
        {
            ClearLabels();
            plot.Clear();
            float w = plotArea.sizeDelta.x, h = plotArea.sizeDelta.y;
            float left = -w / 2 + 150f, right = w / 2 - 20f;
            // 上：專注度 (0～100%)；下：心率
            Rect fr = new Rect(left, 30f, right - left, h / 2 - 70f);
            Rect hr = new Rect(left, -h / 2 + 50f, right - left, h / 2 - 90f);
            float dur = Mathf.Max(1f, s.durationSeconds);
            System.Func<float, float> X = t => left + (right - left) * Mathf.Clamp01(t / dur);

            plot.Rect(fr, new Color(1f, 1f, 1f, 0.04f));
            plot.Rect(hr, new Color(1f, 1f, 1f, 0.04f));
            DynLabel(plotArea, new Vector2(left - 110f, fr.center.y), L.T("專注度", "Focus"), 24, Accent, TextAnchor.MiddleCenter, 90f);
            DynLabel(plotArea, new Vector2(left - 110f, hr.center.y), L.T("心率", "Heart") + "\n<size=18>BPM</size>", 24, new Color(1f, 0.4f, 0.45f), TextAnchor.MiddleCenter, 90f);
            for (int k = 0; k <= 2; k++)
            {
                float y = fr.yMin + fr.height * k / 2f;
                plot.Line(new Vector2(left, y), new Vector2(right, y), 1f, new Color(1f, 1f, 1f, 0.12f));
                DynLabel(plotArea, new Vector2(left - 12f, y), (k * 50) + "%", 16, Dim, TextAnchor.MiddleRight, 60f).rectTransform.pivot = new Vector2(1f, 0.5f);
            }

            float bmin = float.MaxValue, bmax = float.MinValue;
            foreach (MatchSample m in rec.samples) { if (m.bpm <= 0f) continue; bmin = Mathf.Min(bmin, m.bpm); bmax = Mathf.Max(bmax, m.bpm); }
            if (bmin > bmax) { bmin = 60f; bmax = 100f; }
            bmin = Mathf.Floor((bmin - 5f) / 10f) * 10f; bmax = Mathf.Ceil((bmax + 5f) / 10f) * 10f;
            for (int k = 0; k <= 2; k++)
            {
                float y = hr.yMin + hr.height * k / 2f;
                plot.Line(new Vector2(left, y), new Vector2(right, y), 1f, new Color(1f, 1f, 1f, 0.12f));
                DynLabel(plotArea, new Vector2(left - 12f, y), Mathf.RoundToInt(Mathf.Lerp(bmin, bmax, k / 2f)).ToString(), 16, Dim, TextAnchor.MiddleRight, 60f).rectTransform.pivot = new Vector2(1f, 0.5f);
            }

            // 時間軸刻度
            float step = dur <= 60f ? 10f : dur <= 180f ? 30f : dur <= 600f ? 60f : 120f;
            for (float t = 0f; t <= dur + 0.01f; t += step)
            {
                plot.Line(new Vector2(X(t), hr.yMin), new Vector2(X(t), hr.yMin - 8f), 1.5f, Dim);
                DynLabel(plotArea, new Vector2(X(t), hr.yMin - 24f), Mathf.RoundToInt(t) + L.T(" 秒", " s"), 16, Dim, TextAnchor.MiddleCenter, 80f);
            }

            // 玩家每一鏢：直線 + 結果
            int i = 0;
            foreach (DartRecord d in rec.darts)
            {
                if (d.cpu) continue;
                float x = X(d.t);
                plot.Line(new Vector2(x, hr.yMin), new Vector2(x, fr.yMax), 1.5f, new Color(1f, 0.85f, 0.35f, 0.45f));
                float ly = fr.yMax + 14f + (i % 2) * 20f;
                DynLabel(plotArea, new Vector2(x, ly), d.result, 15, new Color(1f, 0.85f, 0.35f), TextAnchor.MiddleCenter, 90f);
                i++;
            }

            // 曲線
            List<Vector2> fp = new List<Vector2>(), hp = new List<Vector2>();
            foreach (MatchSample m in rec.samples)
            {
                fp.Add(new Vector2(X(m.t), fr.yMin + fr.height * Mathf.Clamp01(m.focusGame)));
                if (m.bpm > 0f) hp.Add(new Vector2(X(m.t), hr.yMin + hr.height * Mathf.InverseLerp(bmin, bmax, m.bpm)));
            }
            if (fp.Count > 1) plot.Line(fp, 2.5f, Accent);
            if (hp.Count > 1) plot.Line(hp, 2.5f, new Color(1f, 0.4f, 0.45f));
            if (s.focusSimulated) DynLabel(plotArea, new Vector2(right - 60f, fr.yMax - 16f), L.T("模擬", "simulated"), 18, SimColor, TextAnchor.MiddleRight, 120f);
            if (s.heartSimulated) DynLabel(plotArea, new Vector2(right - 60f, hr.yMax - 16f), L.T("模擬", "simulated"), 18, SimColor, TextAnchor.MiddleRight, 120f);
        }

        void FillLanding(MatchRecorder rec)
        {
            board.Clear();
            for (int k = boardArea.childCount - 1; k >= 0; k--)
            {
                Transform c = boardArea.GetChild(k);
                if (c != board.transform) Destroy(c.gameObject);
            }
            Vector2 c0 = new Vector2(-220f, 0f);
            float R = 260f;
            Color line = new Color(1f, 1f, 1f, 0.35f);
            board.Dot(c0, R, new Color(0.08f, 0.09f, 0.1f, 1f));
            foreach (float r in new[] { Board.RDouble, Board.RDoubleIn, Board.RTripleOut, Board.RTripleIn, Board.ROuterBull, Board.RInnerBull })
                board.Line(StrokeGraphic.Ellipse(c0, r * R, r * R, 72), 1.5f, line);
            for (int i = 0; i < 20; i++)
            {
                float a = (i * 18f - 9f) * Mathf.Deg2Rad;
                Vector2 dir = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
                board.Line(c0 + dir * Board.ROuterBull * R, c0 + dir * R, 1.2f, line);
                float an = i * 18f * Mathf.Deg2Rad;
                Text n = Label("N", boardArea, c0 + new Vector2(Mathf.Sin(an), Mathf.Cos(an)) * R * 1.1f, new Vector2(50, 30), 20, Dim, TextAnchor.MiddleCenter);
                n.text = Board.Numbers[i].ToString();
            }
            int count = 0;
            foreach (DartRecord d in rec.darts)
            {
                if (d.cpu) continue;
                Vector2 p = c0 + Vector2.ClampMagnitude(d.landing, 1.25f) * R;
                Color col = Color.Lerp(LowFocus, HighFocus, Mathf.Clamp01(d.focusGame));
                board.Dot(p, 9f, new Color(0f, 0f, 0f, 0.8f));
                board.Dot(p, 6.5f, col);
                count++;
            }
            // 圖例：專注度色條
            Vector2 lg = new Vector2(330f, 120f);
            for (int i = 0; i < 40; i++)
            {
                float t = i / 39f;
                board.Rect(new Rect(lg.x + i * 9f, lg.y, 9.5f, 24f), Color.Lerp(LowFocus, HighFocus, t));
            }
            Label("Lg", boardArea, lg + new Vector2(180f, 50f), new Vector2(420, 36), 24, Color.white, TextAnchor.MiddleCenter).text = L.T("射出時的專注度", "Focus at release");
            Label("Lo", boardArea, lg + new Vector2(0f, -26f), new Vector2(80, 30), 20, Dim, TextAnchor.MiddleLeft).text = L.T("低 0%", "low 0%");
            Label("Hi", boardArea, lg + new Vector2(360f, -26f), new Vector2(100, 30), 20, Dim, TextAnchor.MiddleRight).text = L.T("高 100%", "high 100%");
            Label("Info", boardArea, new Vector2(510f, -60f), new Vector2(560, 160), 26, Color.white, TextAnchor.UpperLeft).text =
                count > 0 ? L.T("玩家 " + count + " 鏢的落點\n點的顏色 = 射出瞬間的專注度\n（落在靶外的鏢畫在外圈）",
                                "Where your " + count + " darts landed\nDot colour = focus at release\n(misses are drawn on the outer ring)")
                          : L.T("這場玩家沒有射鏢", "You threw no darts this match");
        }

        // ------------------------------------------------------------ 按鈕指到時變色

        void LateUpdate()
        {
            if (!Visible || pointer == null) return;
            RectTransform h = pointer.Hovered != null ? pointer.Hovered.rect : null;
            RectTransform[] b = { ReplayButton, MenuButton, NextButton };
            for (int i = 0; i < 3; i++)
            {
                bool on = b[i] == h;
                buttonImgs[i].color = on ? (pointer.Armed ? new Color(0.25f, 0.88f, 1f, 0.55f) : new Color(1f, 1f, 1f, 0.25f)) : new Color(1f, 1f, 1f, 0.1f);
            }
        }
    }
}
