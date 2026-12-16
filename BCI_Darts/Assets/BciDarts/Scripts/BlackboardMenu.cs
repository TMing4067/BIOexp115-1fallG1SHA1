// 開始畫面：飛鏢機台左側牆上的實體 3D 黑板 (全部由程式產生)。
//   板面 = 程式產生的深墨綠貼圖 (擦拭痕跡 + 粉筆灰)；木框、粉筆槽、幾支粉筆與板擦；一盞照黑板的聚光燈。
//   選單內容是貼在板面上的 World Space Canvas：粉筆字 (標楷體 / Ink Free)、粉筆線條、選中的項目用粉筆圈起來。
//   黑板在瞄準視角的視野外 (側牆)，不會擋到鏢靶。選項由 DartsGame 加入 (DartsGameFlow.cs)。
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BciDarts
{
    /// <summary>黑板上的一個可選項目。</summary>
    public class ChalkButton
    {
        public RectTransform rect;
        public Text text;
        public Func<bool> isSelected, isEnabled;
        public Action onSelect;
        public bool framed;        // 畫粉筆框 (主要按鈕)
        public Color color;
        public int seed;
        public float alpha = 1f;   // 粉筆字透明度的不規則倍率
        public bool Selected { get { return isSelected != null && isSelected(); } }
        public bool Enabled { get { return isEnabled == null || isEnabled(); } }
    }

    public class BlackboardMenu : MonoBehaviour
    {
        // 粉筆顏色
        public static readonly Color ChalkWhite = new Color(0.95f, 0.93f, 0.85f, 0.92f);
        public static readonly Color ChalkYellow = new Color(1f, 0.9f, 0.45f, 0.95f);
        public static readonly Color ChalkPink = new Color(1f, 0.62f, 0.72f, 0.95f);
        public static readonly Color ChalkBlue = new Color(0.6f, 0.82f, 1f, 0.95f);
        public static readonly Color ChalkGrey = new Color(0.75f, 0.77f, 0.74f, 0.45f);

        // 黑板位置：左側牆 (x ≈ -6.5) 上，面向 +x；選單視角的攝影機在黑板前方 4.6 公尺
        public static readonly Vector3 Center = new Vector3(-6.46f, 0.3f, -3.6f);
        public const float CanvasW = 1700f, CanvasH = 980f, CanvasWorldW = 4.6f;
        public Vector3 ViewPos { get { return Center + new Vector3(4.6f, 0f, 0f); } }
        public Vector3 ViewLook { get { return Center; } }

        public RectTransform Canvas { get; private set; }
        public Font KaiFont { get; private set; }
        public Font InkFont { get; private set; }
        public BlinkPointer pointer;

        StrokeGraphic decor, marks;
        RawImage grain;
        readonly List<ChalkButton> buttons = new List<ChalkButton>();
        string marksKey = "";
        int seedCounter = 11;

        public static BlackboardMenu Build(Transform root, SceneRefs refs, Font fallback)
        {
            GameObject go = new GameObject("Blackboard");
            go.transform.SetParent(root, false);
            go.transform.position = Center;
            // 本地 +z 指向牆內 (世界 -x)：Canvas 從前方 (世界 +x) 看是正的，本地 +x = 世界 +z (觀看者的右邊)
            go.transform.rotation = Quaternion.Euler(0f, -90f, 0f);
            BlackboardMenu b = go.AddComponent<BlackboardMenu>();
            b.BuildGeometry(root, refs);
            b.BuildCanvas(fallback);
            return b;
        }

        // ------------------------------------------------------------ 3D 黑板

        void BuildGeometry(Transform root, SceneRefs refs)
        {
            // 左側牆 (跟著 Cricket 深色主題變暗)
            Color cWall = new Color(0.10f, 0.105f, 0.12f);
            Material wall = SceneBuilder.Themed(refs, Mats.Lit(cWall, 0.1f), cWall, new Color(0.008f, 0.008f, 0.01f));
            GameObject w = Box(root, "SideWall", new Vector3(-6.62f, 1f, -4.5f), new Vector3(0.2f, 16f, 15f), wall);
            w.transform.rotation = Quaternion.identity;

            Material surface = Mats.Lit(Color.white, 0.12f);
            Texture2D tex = BoardTexture();
            if (surface.HasProperty("_BaseMap")) surface.SetTexture("_BaseMap", tex);
            if (surface.HasProperty("_MainTex")) surface.SetTexture("_MainTex", tex);
            Material wood = Mats.Lit(new Color(0.34f, 0.2f, 0.1f), 0.35f);
            Material woodDark = Mats.Lit(new Color(0.22f, 0.13f, 0.07f), 0.3f);
            Material felt = Mats.Lit(new Color(0.18f, 0.18f, 0.2f), 0.05f);

            float bw = 4.95f, bh = 2.95f, fr = 0.13f;
            Local("Surface", new Vector3(0f, 0f, 0.02f), new Vector3(bw, bh, 0.04f), surface);
            Local("FrameTop", new Vector3(0f, bh / 2 + fr / 2, -0.02f), new Vector3(bw + 2 * fr, fr, 0.12f), wood);
            Local("FrameBottom", new Vector3(0f, -bh / 2 - fr / 2, -0.02f), new Vector3(bw + 2 * fr, fr, 0.12f), wood);
            Local("FrameLeft", new Vector3(-bw / 2 - fr / 2, 0f, -0.02f), new Vector3(fr, bh, 0.12f), wood);
            Local("FrameRight", new Vector3(bw / 2 + fr / 2, 0f, -0.02f), new Vector3(fr, bh, 0.12f), wood);
            // 粉筆槽
            float ty = -bh / 2 - fr - 0.02f;
            Local("Tray", new Vector3(0f, ty, -0.12f), new Vector3(bw - 0.3f, 0.05f, 0.26f), woodDark);
            Local("TrayLip", new Vector3(0f, ty + 0.04f, -0.24f), new Vector3(bw - 0.3f, 0.06f, 0.025f), woodDark);
            // 幾支粉筆與板擦
            Color[] chalkCols = { new Color(0.95f, 0.94f, 0.9f), new Color(1f, 0.9f, 0.45f), new Color(1f, 0.65f, 0.75f), new Color(0.95f, 0.94f, 0.9f) };
            float[] cx = { -1.6f, -1.32f, -1.12f, 0.9f };
            for (int i = 0; i < cx.Length; i++)
            {
                GameObject c = Local("Chalk" + i, new Vector3(cx[i], ty + 0.045f, -0.12f), new Vector3(0.2f - i * 0.03f, 0.035f, 0.035f), Mats.Lit(chalkCols[i], 0.05f));
                c.transform.localRotation = Quaternion.Euler(0f, (i * 37) % 30 - 15, 0f);
            }
            Local("EraserFelt", new Vector3(1.6f, ty + 0.045f, -0.12f), new Vector3(0.36f, 0.04f, 0.13f), felt);
            Local("EraserTop", new Vector3(1.6f, ty + 0.085f, -0.12f), new Vector3(0.36f, 0.045f, 0.13f), wood);

            // 照黑板的小聚光燈
            GameObject lg = new GameObject("Blackboard Spot");
            lg.transform.SetParent(root, false);
            lg.transform.position = Center + new Vector3(2.6f, 2.9f, 0f);
            lg.transform.rotation = Quaternion.LookRotation((Center + new Vector3(0f, -0.2f, 0f)) - lg.transform.position);
            Light l = lg.AddComponent<Light>();
            l.type = LightType.Spot;
            l.color = new Color(1f, 0.93f, 0.8f);
            l.intensity = 5f;
            l.range = 9f;
            l.spotAngle = 80f;
            l.innerSpotAngle = 45f;
            l.shadows = LightShadows.None;
        }

        GameObject Local(string name, Vector3 pos, Vector3 size, Material m)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            Collider col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = pos;
            go.transform.localScale = size;
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }

        static GameObject Box(Transform parent, string name, Vector3 pos, Vector3 size, Material m)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            Collider col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.localScale = size;
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }

        /// <summary>板面貼圖：深墨綠底 + 大片的擦拭痕跡 + 細小的粉筆灰。</summary>
        static Texture2D BoardTexture()
        {
            const int W = 512, H = 312;
            Texture2D tex = new Texture2D(W, H, TextureFormat.RGBA32, true);
            tex.wrapMode = TextureWrapMode.Clamp;
            Color32[] px = new Color32[W * H];
            System.Random rng = new System.Random(3);
            Color baseC = new Color(0.085f, 0.15f, 0.12f);
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    float u = (float)x / W, v = (float)y / H;
                    // 擦拭痕跡：沿水平方向拉長的低頻雜訊 + 幾道弧形
                    float wipe = Mathf.PerlinNoise(u * 3f, v * 14f) * 0.05f + Mathf.PerlinNoise(u * 9f + 3f, v * 2f) * 0.03f;
                    float arc = Mathf.Abs(Mathf.Sin((u * 6f + v * 1.5f) * Mathf.PI)) > 0.97f ? 0.012f : 0f;
                    float dust = rng.NextDouble() < 0.02 ? (float)rng.NextDouble() * 0.08f : 0f;
                    float g = wipe + arc + dust + ((float)rng.NextDouble() - 0.5f) * 0.012f;
                    px[y * W + x] = new Color(baseC.r + g * 0.9f, baseC.g + g, baseC.b + g * 0.9f, 1f);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(true);
            return tex;
        }

        // ------------------------------------------------------------ 粉筆字的 Canvas

        void BuildCanvas(Font fallback)
        {
            KaiFont = OsFont(fallback, "DFKai-SB", "標楷體", "BiauKai", "KaiTi");
            InkFont = OsFont(KaiFont, "Ink Free", "Segoe Print", "Segoe Script");

            GameObject cgo = new GameObject("MenuCanvas", typeof(RectTransform));
            RectTransform rt = (RectTransform)cgo.transform;
            rt.SetParent(transform, false);
            rt.localPosition = new Vector3(0f, 0.02f, -0.006f);
            rt.localRotation = Quaternion.identity;
            float s = CanvasWorldW / CanvasW;
            rt.localScale = new Vector3(s, s, s);
            rt.sizeDelta = new Vector2(CanvasW, CanvasH);
            rt.pivot = new Vector2(0.5f, 0.5f);
            Canvas c = cgo.AddComponent<Canvas>();
            c.renderMode = RenderMode.WorldSpace;
            CanvasScaler sc = cgo.AddComponent<CanvasScaler>();
            sc.dynamicPixelsPerUnit = 2.5f;
            Canvas = rt;

            decor = StrokeGraphic.Create("Decor", rt);
            marks = StrokeGraphic.Create("Marks", rt);
        }

        /// <summary>依序找系統字型 (優先手寫感)，找不到時用 fallback。</summary>
        static Font OsFont(Font fallback, params string[] names)
        {
            string[] installed;
            try { installed = Font.GetOSInstalledFontNames(); }
            catch (Exception) { return fallback; }
            foreach (string n in names)
            {
                if (Array.IndexOf(installed, n) < 0) continue;
                try
                {
                    Font f = Font.CreateDynamicFontFromOSFont(n, 48);
                    if (f != null) return f;
                }
                catch (Exception) { }
            }
            return fallback;
        }

        static bool HasCjk(string s)
        {
            foreach (char ch in s) if (ch >= 0x2E80) return true;
            return false;
        }

        /// <summary>粉筆字：中文用標楷體、英數用手寫字型；透明度與角度稍微不規則。</summary>
        public Text AddText(string s, Vector2 pos, Vector2 size, int fontSize, Color c, TextAnchor align, Vector2 pivot)
        {
            GameObject go = new GameObject("Chalk " + s, typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(Canvas, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            System.Random rng = new System.Random(seedCounter++);
            rt.localRotation = Quaternion.Euler(0f, 0f, ((float)rng.NextDouble() - 0.5f) * 2.2f);
            Text t = go.AddComponent<Text>();
            t.font = HasCjk(s) ? KaiFont : InkFont;
            t.fontSize = fontSize;
            t.alignment = align;
            c.a *= 0.86f + 0.14f * (float)rng.NextDouble();
            t.color = c;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.supportRichText = true;
            t.raycastTarget = false;
            t.text = s;
            return t;
        }

        /// <summary>可選項目：rect 就是命中範圍 (另加 padding)。</summary>
        public ChalkButton AddButton(string label, Vector2 center, Vector2 size, int fontSize, Color c, bool framed)
        {
            GameObject go = new GameObject("Item " + label, typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(Canvas, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = center;
            rt.sizeDelta = size;
            ChalkButton b = new ChalkButton();
            b.rect = rt;
            b.color = c;
            b.framed = framed;
            b.seed = seedCounter++;
            b.text = AddText(label, Vector2.zero, size, fontSize, c, TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f));
            b.text.rectTransform.SetParent(rt, false);
            b.text.rectTransform.anchoredPosition = Vector2.zero;
            b.text.horizontalOverflow = HorizontalWrapMode.Wrap;
            // 英文標籤較長時自動縮小字，不超出項目範圍 (中英文切換)
            b.text.resizeTextForBestFit = true;
            b.text.resizeTextMinSize = 18;
            b.text.resizeTextMaxSize = fontSize;
            b.alpha = b.text.color.a / Mathf.Max(0.01f, c.a);
            buttons.Add(b);
            return b;
        }

        /// <summary>靜態裝飾 (標題底線、框線、塗鴉)。</summary>
        public StrokeGraphic Decor { get { return decor; } }

        /// <summary>粉筆顆粒：在所有字與線條上蓋一層板面顏色的斑點，讓字看起來是粉筆寫的。最後呼叫一次。</summary>
        public void FinishLayout()
        {
            GameObject go = new GameObject("Grain", typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(Canvas, false);
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            grain = go.AddComponent<RawImage>();
            grain.texture = GrainTexture();
            grain.uvRect = new Rect(0f, 0f, 7f, 4f);
            grain.raycastTarget = false;
            marks.transform.SetAsLastSibling();
            grain.transform.SetAsLastSibling();
        }

        static Texture2D GrainTexture()
        {
            const int N = 256;
            Texture2D tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Repeat;
            tex.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[N * N];
            System.Random rng = new System.Random(9);
            for (int i = 0; i < px.Length; i++)
            {
                double r = rng.NextDouble();
                byte a = r < 0.28 ? (byte)(60 + rng.Next(110)) : (byte)0;
                px[i] = new Color32(22, 38, 31, a);
            }
            tex.SetPixels32(px);
            tex.Apply();
            return tex;
        }

        // ------------------------------------------------------------ 每幀：選中 / 待選的粉筆記號

        void LateUpdate()
        {
            if (Canvas == null) return;
            PointerTarget hov = pointer != null ? pointer.Hovered : null;
            ChalkButton hb = hov != null ? hov.tag as ChalkButton : null;
            bool armed = pointer != null && pointer.Armed;
            System.Text.StringBuilder key = new System.Text.StringBuilder();
            foreach (ChalkButton b in buttons)
            {
                bool sel = b.Selected, en = b.Enabled, h = b == hb;
                key.Append(sel ? 'S' : '-').Append(en ? 'E' : '-').Append(h ? (armed ? 'A' : 'H') : '-');
                Color c = en ? (sel ? ChalkYellow : b.color) : ChalkGrey;
                if (h && en) c = Color.Lerp(c, Color.white, 0.35f);
                b.text.color = new Color(c.r, c.g, c.b, c.a * b.alpha);
            }
            string k = key.ToString();
            if (k == marksKey) return;
            marksKey = k;
            marks.Clear();
            foreach (ChalkButton b in buttons)
            {
                Vector2 p = b.rect.anchoredPosition, sz = b.rect.sizeDelta;
                if (b.framed)
                {
                    Rect r = new Rect(p - sz * 0.5f, sz);
                    List<Vector2> box = new List<Vector2> { new Vector2(r.xMin, r.yMin), new Vector2(r.xMin, r.yMax), new Vector2(r.xMax, r.yMax), new Vector2(r.xMax, r.yMin) };
                    marks.Chalk(box, 4.5f, b.Enabled ? b.color : ChalkGrey, b.seed, 2f, true);
                }
                if (b.Selected && b.Enabled)
                    marks.ChalkCircle(p, sz.x * 0.5f + 6f, sz.y * 0.5f + 2f, 5f, ChalkYellow, b.seed + 7);
                if (b == hb && b.Enabled)
                {
                    // 待選：粉紅色粉筆底線 (待選時加粗)
                    float y = p.y - sz.y * 0.5f + 8f;
                    List<Vector2> ul = new List<Vector2> { new Vector2(p.x - sz.x * 0.42f, y), new Vector2(p.x + sz.x * 0.42f, y - 3f) };
                    marks.Chalk(ul, armed ? 9f : 5f, ChalkPink, b.seed + 3, 1.5f);
                }
            }
        }
    }
}
