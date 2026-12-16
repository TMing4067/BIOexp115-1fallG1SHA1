// 自訂 UI 圖形：用網格畫折線、圓、橢圓與實心圓點。
// 黑板上的粉筆線條 (加上不規則的粗細與透明度)、賽後報告的曲線與落點圖都用它，不需要外部套件。
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BciDarts
{
    // Unity 6 的 Graphic 不會自動加 CanvasRenderer (Image / Text 各自有加)，沒有它就畫不出來
    [RequireComponent(typeof(CanvasRenderer))]
    public class StrokeGraphic : MaskableGraphic
    {
        struct Seg { public Vector2 a, b; public float wa, wb; public Color ca, cb; }
        struct Disc { public Vector2 c; public float r; public Color col; }
        struct Quad { public Vector2 a, b, c, d; public Color col; }

        readonly List<Seg> segs = new List<Seg>();
        readonly List<Disc> discs = new List<Disc>();
        readonly List<Quad> quads = new List<Quad>();

        public void Clear()
        {
            segs.Clear(); discs.Clear(); quads.Clear();
            SetVerticesDirty();
        }

        /// <summary>一般折線 (報告曲線用)：固定粗細與顏色。</summary>
        public void Line(IList<Vector2> pts, float width, Color c, bool closed = false)
        {
            int n = pts.Count;
            for (int i = 0; i + 1 < n; i++) AddSeg(pts[i], pts[i + 1], width, width, c, c);
            if (closed && n > 2) AddSeg(pts[n - 1], pts[0], width, width, c, c);
            SetVerticesDirty();
        }

        public void Line(Vector2 a, Vector2 b, float width, Color c)
        {
            AddSeg(a, b, width, width, c, c);
            SetVerticesDirty();
        }

        /// <summary>粉筆線：沿線的粗細與透明度不規則變化，並稍微抖動 (seed 固定 → 每次畫出來一樣)。</summary>
        public void Chalk(IList<Vector2> pts, float width, Color c, int seed, float jitter = 1.5f, bool closed = false)
        {
            System.Random rng = new System.Random(seed);
            List<Vector2> p = new List<Vector2>();
            // 先細分，讓粗細變化看得出來
            int n = pts.Count;
            int count = closed ? n : n - 1;
            for (int i = 0; i < count; i++)
            {
                Vector2 a = pts[i], b = pts[(i + 1) % n];
                int k = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / 9f));
                for (int j = 0; j < k; j++) p.Add(Vector2.Lerp(a, b, (float)j / k));
            }
            if (!closed) p.Add(pts[n - 1]); else p.Add(p[0]);
            float prevW = width, prevA = c.a;
            Vector2 prev = p[0];
            for (int i = 1; i < p.Count; i++)
            {
                Vector2 q = p[i] + new Vector2((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) * jitter;
                float w = width * (0.75f + 0.5f * (float)rng.NextDouble());
                float al = c.a * (0.55f + 0.45f * (float)rng.NextDouble());
                if (rng.NextDouble() < 0.06) al *= 0.25f;    // 粉筆偶爾斷斷續續
                Color ca = c; ca.a = prevA;
                Color cb = c; cb.a = al;
                AddSeg(prev, q, prevW, w, ca, cb);
                prev = q; prevW = w; prevA = al;
            }
            SetVerticesDirty();
        }

        public static List<Vector2> Ellipse(Vector2 center, float rx, float ry, int steps = 48, float startDeg = 0f, float sweepDeg = 360f)
        {
            List<Vector2> pts = new List<Vector2>();
            for (int i = 0; i <= steps; i++)
            {
                float a = (startDeg + sweepDeg * i / steps) * Mathf.Deg2Rad;
                pts.Add(center + new Vector2(Mathf.Cos(a) * rx, Mathf.Sin(a) * ry));
            }
            return pts;
        }

        /// <summary>手畫的圈：比一圈多畫一點、半徑略不規則 (粉筆圈選)。</summary>
        public void ChalkCircle(Vector2 center, float rx, float ry, float width, Color c, int seed)
        {
            System.Random rng = new System.Random(seed);
            float start = (float)rng.NextDouble() * 360f;
            List<Vector2> pts = new List<Vector2>();
            int steps = 56;
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps;
                float a = (start + 385f * t) * Mathf.Deg2Rad;
                float wob = 1f + 0.035f * Mathf.Sin(t * 13f + seed) + 0.05f * t;
                pts.Add(center + new Vector2(Mathf.Cos(a) * rx * wob, Mathf.Sin(a) * ry * wob));
            }
            Chalk(pts, width, c, seed + 1, 1.2f);
        }

        public void Dot(Vector2 center, float radius, Color c)
        {
            discs.Add(new Disc { c = center, r = radius, col = c });
            SetVerticesDirty();
        }

        public void Rect(Rect r, Color c)
        {
            quads.Add(new Quad { a = new Vector2(r.xMin, r.yMin), b = new Vector2(r.xMin, r.yMax), c = new Vector2(r.xMax, r.yMax), d = new Vector2(r.xMax, r.yMin), col = c });
            SetVerticesDirty();
        }

        void AddSeg(Vector2 a, Vector2 b, float wa, float wb, Color ca, Color cb)
        {
            if ((b - a).sqrMagnitude < 1e-6f) return;
            segs.Add(new Seg { a = a, b = b, wa = wa, wb = wb, ca = ca, cb = cb });
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Color tint = color;
            foreach (Quad q in quads)
            {
                int i0 = vh.currentVertCount;
                Color c = q.col * tint;
                vh.AddVert(q.a, c, Vector2.zero); vh.AddVert(q.b, c, Vector2.zero);
                vh.AddVert(q.c, c, Vector2.zero); vh.AddVert(q.d, c, Vector2.zero);
                vh.AddTriangle(i0, i0 + 1, i0 + 2); vh.AddTriangle(i0, i0 + 2, i0 + 3);
            }
            foreach (Seg s in segs)
            {
                Vector2 d = (s.b - s.a).normalized;
                Vector2 n = new Vector2(-d.y, d.x);
                // 兩端各延長半個線寬，轉角處才不會有缺口
                Vector2 a = s.a - d * (s.wa * 0.35f), b = s.b + d * (s.wb * 0.35f);
                int i0 = vh.currentVertCount;
                Color ca = s.ca * tint, cb = s.cb * tint;
                vh.AddVert(a + n * s.wa * 0.5f, ca, Vector2.zero);
                vh.AddVert(a - n * s.wa * 0.5f, ca, Vector2.zero);
                vh.AddVert(b - n * s.wb * 0.5f, cb, Vector2.zero);
                vh.AddVert(b + n * s.wb * 0.5f, cb, Vector2.zero);
                vh.AddTriangle(i0, i0 + 1, i0 + 2); vh.AddTriangle(i0, i0 + 2, i0 + 3);
            }
            foreach (Disc dsc in discs)
            {
                int i0 = vh.currentVertCount;
                Color c = dsc.col * tint;
                vh.AddVert(dsc.c, c, Vector2.zero);
                const int k = 16;
                for (int i = 0; i <= k; i++)
                {
                    float a = i * Mathf.PI * 2f / k;
                    vh.AddVert(dsc.c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * dsc.r, c, Vector2.zero);
                }
                for (int i = 0; i < k; i++) vh.AddTriangle(i0, i0 + 1 + i, i0 + 2 + i);
            }
        }

        /// <summary>在 parent 底下建立一個填滿 parent 的 StrokeGraphic (座標 = parent 的本地座標，原點在中心)。</summary>
        public static StrokeGraphic Create(string name, Transform parent)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = ((RectTransform)parent).rect.size;
            StrokeGraphic g = go.AddComponent<StrokeGraphic>();
            g.raycastTarget = false;
            return g;
        }
    }
}
