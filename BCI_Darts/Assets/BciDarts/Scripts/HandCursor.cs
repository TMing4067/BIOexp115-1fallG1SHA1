// 非瞄準畫面的游標：伸出食指的手 (程式產生的 Sprite)。熱點在指尖。
//   黑板上：米白色、粉筆筆觸 (邊緣粗糙、帶粉筆灰)。其他畫面：白色加深色描邊。
//   指尖周圍的圓環顯示待選 (0.25 秒) / 長按 (2 秒) 的填滿進度；眨眼選取時手「點下去」(縮小再回彈)。
//   手部追蹤連線中但沒有偵測到手時，手變灰並顯示「未偵測到手」。
using UnityEngine;
using UnityEngine.UI;

namespace BciDarts
{
    public class HandCursor : MonoBehaviour
    {
        // 手的貼圖：指尖在 (TipU, TipV) (貼圖座標 0～1)
        const int TexSize = 128;
        const float TipU = 0.40f, TipV = 0.985f;

        RectTransform root;
        Image hand, ringBack, ringFill;
        Text label, lostLabel;
        float clickStart = -99f;
        Color handColor;
        static Sprite chalkSprite, screenSprite, ringSprite;

        /// <summary>chalk = 黑板用的粉筆手；size = 手的高度 (父畫布的單位)。</summary>
        public static HandCursor Create(Transform parent, bool chalk, float size, Font font, int fontSize)
        {
            GameObject go = new GameObject(chalk ? "ChalkHand" : "Hand", typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = Vector2.zero;
            HandCursor h = go.AddComponent<HandCursor>();
            h.root = rt;

            if (ringSprite == null) ringSprite = ProcMesh.RoundedSprite(64, 31, 5f);
            float ring = size * 0.62f;
            h.ringBack = MakeImage("RingBack", rt, ringSprite, ring, new Color(1f, 1f, 1f, chalk ? 0.18f : 0.25f));
            h.ringFill = MakeImage("Ring", rt, ringSprite, ring, chalk ? new Color(1f, 0.92f, 0.45f, 0.95f) : new Color(0.3f, 0.9f, 1f, 1f));
            h.ringFill.type = Image.Type.Filled;
            h.ringFill.fillMethod = Image.FillMethod.Radial360;
            h.ringFill.fillOrigin = (int)Image.Origin360.Top;
            h.ringFill.fillClockwise = true;

            Sprite s = chalk ? (chalkSprite != null ? chalkSprite : (chalkSprite = MakeHand(true)))
                             : (screenSprite != null ? screenSprite : (screenSprite = MakeHand(false)));
            h.hand = MakeImage("Hand", rt, s, size, Color.white);
            // 熱點 = 指尖：把圖片的指尖對齊游標原點
            h.hand.rectTransform.pivot = new Vector2(TipU, TipV);
            h.hand.rectTransform.anchoredPosition = Vector2.zero;
            h.handColor = chalk ? new Color(0.95f, 0.93f, 0.85f, 0.95f) : Color.white;

            // 小字放在手的下方，不會蓋住指著的項目文字
            h.label = MakeText("Hint", rt, font, fontSize, chalk ? new Color(1f, 0.92f, 0.5f) : Color.white, new Vector2(-size * 0.2f, -size * 1.15f));
            h.lostLabel = MakeText("Lost", rt, font, fontSize, new Color(0.75f, 0.75f, 0.78f), new Vector2(-size * 0.2f, -size * 1.15f - fontSize * 1.3f));
            if (!chalk)
            {
                foreach (Text t in new[] { h.label, h.lostLabel })
                {
                    Outline o = t.gameObject.AddComponent<Outline>();
                    o.effectColor = new Color(0f, 0f, 0f, 0.9f);
                    o.effectDistance = new Vector2(2f, -2f);
                }
            }
            h.SetState(0f, null, false);
            return h;
        }

        static Image MakeImage(string name, RectTransform parent, Sprite s, float size, Color c)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(size, size);
            Image img = go.AddComponent<Image>();
            img.sprite = s;
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        static Text MakeText(string name, RectTransform parent, Font font, int size, Color c, Vector2 pos)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = new Vector2(size * 8f, size * 1.4f);
            Text t = go.AddComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.color = c;
            t.alignment = TextAnchor.MiddleLeft;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        public RectTransform Rect { get { return root; } }

        public void SetVisible(bool on) { if (gameObject.activeSelf != on) gameObject.SetActive(on); }

        /// <summary>progress = 填滿環 (0 = 不顯示)；hint = 指尖旁的小字 (null = 不顯示)；lost = 未偵測到手 (變灰)。</summary>
        public void SetState(float progress, string hint, bool lost)
        {
            bool ring = progress > 0.001f && !lost;
            ringBack.enabled = ring;
            ringFill.enabled = ring;
            ringFill.fillAmount = Mathf.Clamp01(progress);
            label.text = hint ?? "";
            label.enabled = hint != null && !lost;
            lostLabel.enabled = lost;
            if (lost) lostLabel.text = L.T("未偵測到手", "No hand detected");
            hand.color = lost ? new Color(0.5f, 0.5f, 0.52f, 0.7f) : handColor;
        }

        /// <summary>靠近畫面右緣時，小字改放在手的左側 (不會跑出畫面)。</summary>
        public void SetLabelLeft(bool left)
        {
            foreach (Text t in new[] { label, lostLabel })
            {
                RectTransform r = t.rectTransform;
                float x = Mathf.Abs(r.anchoredPosition.x);
                r.pivot = new Vector2(left ? 1f : 0f, 0.5f);
                r.anchoredPosition = new Vector2(left ? x : -x, r.anchoredPosition.y);
                t.alignment = left ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
            }
        }

        /// <summary>眨眼選取：手點下去 (縮小再回彈)。</summary>
        public void Click() { clickStart = Time.unscaledTime; }

        void Update()
        {
            float t = (Time.unscaledTime - clickStart) / 0.22f;
            float s = t < 1f ? 1f - 0.22f * Mathf.Sin(Mathf.PI * Mathf.Clamp01(t)) : 1f;
            hand.rectTransform.localScale = new Vector3(s, s, 1f);
        }

        // ------------------------------------------------------------ 程式繪製的手

        static float Capsule(Vector2 p, Vector2 a, Vector2 b, float r)
        {
            Vector2 pa = p - a, ba = b - a;
            float h = Mathf.Clamp01(Vector2.Dot(pa, ba) / ba.sqrMagnitude);
            return (pa - ba * h).magnitude - r;
        }

        static float RoundBox(Vector2 p, Vector2 c, Vector2 half, float r)
        {
            Vector2 q = new Vector2(Mathf.Abs(p.x - c.x), Mathf.Abs(p.y - c.y)) - half + new Vector2(r, r);
            return new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
        }

        /// <summary>手的距離場 (貼圖座標 0～1，負 = 手的內部)：食指、手掌、彎起的三指、拇指、袖口。</summary>
        static float HandSdf(Vector2 p)
        {
            float d = Capsule(p, new Vector2(TipU, 0.50f), new Vector2(TipU, TipV - 0.075f), 0.072f);   // 食指
            d = Mathf.Min(d, RoundBox(p, new Vector2(0.53f, 0.34f), new Vector2(0.2f, 0.19f), 0.08f));  // 手掌
            d = Mathf.Min(d, Capsule(p, new Vector2(0.53f, 0.50f), new Vector2(0.56f, 0.56f), 0.065f));  // 中指 (彎)
            d = Mathf.Min(d, Capsule(p, new Vector2(0.63f, 0.47f), new Vector2(0.66f, 0.53f), 0.062f));  // 無名指
            d = Mathf.Min(d, Capsule(p, new Vector2(0.71f, 0.42f), new Vector2(0.73f, 0.47f), 0.055f));  // 小指
            d = Mathf.Min(d, Capsule(p, new Vector2(0.36f, 0.33f), new Vector2(0.22f, 0.46f), 0.06f));   // 拇指
            d = Mathf.Min(d, RoundBox(p, new Vector2(0.54f, 0.09f), new Vector2(0.17f, 0.075f), 0.02f)); // 袖口
            return d;
        }

        /// <summary>指節的折線 (彎起的手指之間)：在手的內部畫細線，讓形狀更容易辨認。</summary>
        static float CreaseSdf(Vector2 p)
        {
            float d = Capsule(p, new Vector2(0.58f, 0.43f), new Vector2(0.60f, 0.52f), 0.004f);
            d = Mathf.Min(d, Capsule(p, new Vector2(0.67f, 0.40f), new Vector2(0.69f, 0.48f), 0.004f));
            d = Mathf.Min(d, Capsule(p, new Vector2(0.37f, 0.17f), new Vector2(0.71f, 0.17f), 0.004f));  // 袖口線
            return d;
        }

        static Sprite MakeHand(bool chalk)
        {
            Texture2D tex = new Texture2D(TexSize, TexSize, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[TexSize * TexSize];
            System.Random rng = new System.Random(5);
            float px1 = 1f / TexSize;
            float outline = chalk ? 0f : 0.035f;
            Vector2 shadowOff = new Vector2(0.025f, -0.03f);
            for (int y = 0; y < TexSize; y++)
            {
                for (int x = 0; x < TexSize; x++)
                {
                    Vector2 p = new Vector2((x + 0.5f) * px1, (y + 0.5f) * px1);
                    float d = HandSdf(p);
                    float noise = chalk ? (Mathf.PerlinNoise(p.x * 40f, p.y * 40f) - 0.5f) * 0.02f : 0f;
                    d += noise;   // 粉筆：邊緣略粗糙
                    float fill = Mathf.Clamp01(0.5f - d / px1);
                    float edge = outline > 0f ? Mathf.Clamp01(0.5f - (d - outline) / px1) : fill;
                    float shadow = Mathf.Clamp01(0.5f - (HandSdf(p - shadowOff) - outline) / (px1 * 3f)) * 0.35f;
                    Color c;
                    if (chalk)
                    {
                        // 米白粉筆：內部透明度不規則 (粉筆灰)，指節線略暗
                        float grain = 0.72f + 0.28f * (float)rng.NextDouble();
                        if (rng.NextDouble() < 0.05) grain *= 0.4f;
                        float crease = Mathf.Clamp01(0.5f - CreaseSdf(p) / px1);
                        float a = fill * grain * (1f - 0.5f * crease);
                        Color body = new Color(1f, 1f, 1f, a);
                        Color sh = new Color(0f, 0.05f, 0.03f, shadow * (1f - fill));
                        c = body.a > 0.001f ? body : sh;
                        // 邊緣外的粉筆灰
                        if (fill < 0.1f && d < 0.03f && rng.NextDouble() < 0.12) c = new Color(1f, 1f, 1f, 0.25f);
                    }
                    else
                    {
                        float crease = Mathf.Clamp01(0.5f - CreaseSdf(p) / px1);
                        Color body = Color.Lerp(Color.white, new Color(0.12f, 0.12f, 0.15f), crease * fill);
                        Color line = new Color(0.08f, 0.08f, 0.1f, 1f);
                        // 白色手 + 深色描邊 + 柔和陰影
                        Color inner = Color.Lerp(line, body, fill);
                        inner.a = edge;
                        Color sh = new Color(0f, 0f, 0f, shadow);
                        c = inner.a > 0.001f ? Color.Lerp(sh, inner, inner.a) : sh;
                        c.a = Mathf.Max(inner.a, sh.a);
                    }
                    px[y * TexSize + x] = c;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, false);
            return Sprite.Create(tex, new Rect(0, 0, TexSize, TexSize), new Vector2(TipU, TipV), 100f);
        }
    }
}
