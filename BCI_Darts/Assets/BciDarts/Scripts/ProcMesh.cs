// 程序化網格與貼圖：所有 3D 物件與 UI 圓角圖都由程式產生，不需要任何美術檔案。
// 平面網格一律面向 -Z (朝向玩家/攝影機)。
using UnityEngine;

namespace BciDarts
{
    public static class ProcMesh
    {
        /// <summary>扇形環。角度自正上方起順時針 (度)。</summary>
        public static Mesh RingSector(float rIn, float rOut, float a0Deg, float a1Deg, int steps)
        {
            Vector3[] v = new Vector3[(steps + 1) * 2];
            Vector3[] n = new Vector3[v.Length];
            Vector2[] uv = new Vector2[v.Length];
            int[] t = new int[steps * 6];
            for (int i = 0; i <= steps; i++)
            {
                float a = Mathf.Lerp(a0Deg, a1Deg, (float)i / steps) * Mathf.Deg2Rad;
                float s = Mathf.Sin(a), c = Mathf.Cos(a);
                v[i * 2] = new Vector3(s * rIn, c * rIn, 0f);
                v[i * 2 + 1] = new Vector3(s * rOut, c * rOut, 0f);
                n[i * 2] = n[i * 2 + 1] = Vector3.back;
                uv[i * 2] = new Vector2((float)i / steps, 0f);
                uv[i * 2 + 1] = new Vector2((float)i / steps, 1f);
            }
            for (int i = 0; i < steps; i++)
            {
                int b = i * 2, k = i * 6;
                t[k] = b; t[k + 1] = b + 1; t[k + 2] = b + 3;
                t[k + 3] = b; t[k + 4] = b + 3; t[k + 5] = b + 2;
            }
            return Make("RingSector", v, n, uv, t);
        }

        /// <summary>就地改變 RingSector 網格的內外半徑與角度範圍 (頂點數不變)，
        /// 每幀調整大小時不必重建網格，線寬也不會隨縮放變粗變細。</summary>
        public static void SetRingSector(Mesh m, float rIn, float rOut, float a0Deg, float a1Deg)
        {
            Vector3[] v = m.vertices;
            int steps = v.Length / 2 - 1;
            for (int i = 0; i <= steps; i++)
            {
                float a = Mathf.Lerp(a0Deg, a1Deg, (float)i / steps) * Mathf.Deg2Rad;
                float s = Mathf.Sin(a), c = Mathf.Cos(a);
                v[i * 2] = new Vector3(s * rIn, c * rIn, 0f);
                v[i * 2 + 1] = new Vector3(s * rOut, c * rOut, 0f);
            }
            m.vertices = v;
            m.RecalculateBounds();
        }

        /// <summary>RingSector 的內緣 / 外緣頂點透明度 (配合支援頂點色的材質做出漸層光暈)。</summary>
        public static Mesh RingAlpha(Mesh ring, float innerAlpha, float outerAlpha)
        {
            Color[] c = new Color[ring.vertexCount];
            for (int i = 0; i < c.Length; i++) c[i] = new Color(1f, 1f, 1f, i % 2 == 0 ? innerAlpha : outerAlpha);
            ring.colors = c;
            return ring;
        }

        /// <summary>半徑 1、切成 rings 圈同心環的圓盤，用來做沿半徑變化的透明度 (SetRadialAlpha)。</summary>
        public static Mesh RingedDisc(int rings, int steps)
        {
            int n = 1 + rings * steps;
            Vector3[] v = new Vector3[n];
            Vector3[] nrm = new Vector3[n];
            Vector2[] uv = new Vector2[n];
            v[0] = Vector3.zero; nrm[0] = Vector3.back; uv[0] = new Vector2(0.5f, 0.5f);
            for (int k = 1; k <= rings; k++)
            {
                float r = (float)k / rings;
                for (int i = 0; i < steps; i++)
                {
                    float a = (float)i / steps * Mathf.PI * 2f;
                    int idx = 1 + (k - 1) * steps + i;
                    v[idx] = new Vector3(Mathf.Sin(a) * r, Mathf.Cos(a) * r, 0f);
                    nrm[idx] = Vector3.back;
                    uv[idx] = new Vector2(0.5f + v[idx].x * 0.5f, 0.5f + v[idx].y * 0.5f);
                }
            }
            int[] t = new int[steps * 3 + (rings - 1) * steps * 6];
            int q = 0;
            for (int i = 0; i < steps; i++)
            {
                t[q++] = 0; t[q++] = 1 + i; t[q++] = 1 + (i + 1) % steps;
            }
            for (int k = 1; k < rings; k++)
            {
                for (int i = 0; i < steps; i++)
                {
                    int a0 = 1 + (k - 1) * steps + i, a1 = 1 + (k - 1) * steps + (i + 1) % steps;
                    int b0 = a0 + steps, b1 = a1 + steps;
                    t[q++] = a0; t[q++] = b0; t[q++] = b1;
                    t[q++] = a0; t[q++] = b1; t[q++] = a1;
                }
            }
            return Make("RingedDisc", v, nrm, uv, t);
        }

        /// <summary>依每個頂點到原點的距離設定透明度 (頂點色的 alpha)。</summary>
        public static void SetRadialAlpha(Mesh m, System.Func<float, float> alphaOfRadius)
        {
            Vector3[] v = m.vertices;
            Color[] c = new Color[v.Length];
            for (int i = 0; i < v.Length; i++) c[i] = new Color(1f, 1f, 1f, alphaOfRadius(v[i].magnitude));
            m.colors = c;
        }

        /// <summary>尖端朝 -Y 的三角形 (寬 w、高 h)，中心在原點。</summary>
        public static Mesh Triangle(float w, float h)
        {
            Vector3[] v = { new Vector3(-w * 0.5f, h * 0.5f, 0), new Vector3(w * 0.5f, h * 0.5f, 0), new Vector3(0, -h * 0.5f, 0) };
            Vector3[] n = { Vector3.back, Vector3.back, Vector3.back };
            Vector2[] uv = { new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 0) };
            int[] t = { 0, 1, 2 };
            return Make("Triangle", v, n, uv, t);
        }

        public static Mesh Disc(float r, int steps)
        {
            Vector3[] v = new Vector3[steps + 2];
            Vector3[] n = new Vector3[v.Length];
            Vector2[] uv = new Vector2[v.Length];
            int[] t = new int[steps * 3];
            v[0] = Vector3.zero; n[0] = Vector3.back; uv[0] = new Vector2(0.5f, 0.5f);
            for (int i = 0; i <= steps; i++)
            {
                float a = (float)i / steps * Mathf.PI * 2f;
                float s = Mathf.Sin(a), c = Mathf.Cos(a);
                v[i + 1] = new Vector3(s * r, c * r, 0f);
                n[i + 1] = Vector3.back;
                uv[i + 1] = new Vector2(0.5f + s * 0.5f, 0.5f + c * 0.5f);
            }
            for (int i = 0; i < steps; i++)
            {
                t[i * 3] = 0; t[i * 3 + 1] = i + 1; t[i * 3 + 2] = i + 2;
            }
            return Make("Disc", v, n, uv, t);
        }

        public static Mesh Quad(float w, float h)
        {
            float x = w * 0.5f, y = h * 0.5f;
            Vector3[] v = { new Vector3(-x, -y, 0), new Vector3(-x, y, 0), new Vector3(x, y, 0), new Vector3(x, -y, 0) };
            Vector3[] n = { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            Vector2[] uv = { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
            int[] t = { 0, 1, 2, 0, 2, 3 };
            return Make("Quad", v, n, uv, t);
        }

        /// <summary>圓筒側壁 (雙面)，軸向為 Z，從 z0 到 z1。</summary>
        public static Mesh Tube(float r, float z0, float z1, int steps)
        {
            Vector3[] v = new Vector3[(steps + 1) * 2];
            Vector3[] n = new Vector3[v.Length];
            Vector2[] uv = new Vector2[v.Length];
            int[] t = new int[steps * 12];
            for (int i = 0; i <= steps; i++)
            {
                float a = (float)i / steps * Mathf.PI * 2f;
                float s = Mathf.Sin(a), c = Mathf.Cos(a);
                v[i * 2] = new Vector3(s * r, c * r, z0);
                v[i * 2 + 1] = new Vector3(s * r, c * r, z1);
                n[i * 2] = n[i * 2 + 1] = new Vector3(s, c, 0f);
                uv[i * 2] = new Vector2((float)i / steps, 0f);
                uv[i * 2 + 1] = new Vector2((float)i / steps, 1f);
            }
            for (int i = 0; i < steps; i++)
            {
                int b = i * 2, k = i * 12;
                t[k] = b; t[k + 1] = b + 1; t[k + 2] = b + 3;
                t[k + 3] = b; t[k + 4] = b + 3; t[k + 5] = b + 2;
                t[k + 6] = b; t[k + 7] = b + 3; t[k + 8] = b + 1;
                t[k + 9] = b; t[k + 10] = b + 2; t[k + 11] = b + 3;
            }
            return Make("Tube", v, n, uv, t);
        }

        /// <summary>飛鏢尾翼的一片 (雙面)，位於本地 YZ 平面，根部在原點、向 -Z 延伸。</summary>
        public static Mesh Fin(float length, float width)
        {
            Vector3 a = new Vector3(0, 0, 0);
            Vector3 b = new Vector3(0, width, -0.35f * length);
            Vector3 c = new Vector3(0, width, -length);
            Vector3 d = new Vector3(0, 0, -0.85f * length);
            Vector3[] v = { a, b, c, d, a, b, c, d };
            Vector3[] n =
            {
                Vector3.right, Vector3.right, Vector3.right, Vector3.right,
                Vector3.left, Vector3.left, Vector3.left, Vector3.left
            };
            Vector2[] uv = new Vector2[8];
            int[] t = { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6 };
            return Make("Fin", v, n, uv, t);
        }

        static Mesh Make(string name, Vector3[] v, Vector3[] n, Vector2[] uv, int[] t)
        {
            Mesh m = new Mesh();
            m.name = name;
            m.vertices = v;
            m.normals = n;
            m.uv = uv;
            m.triangles = t;
            m.RecalculateBounds();
            return m;
        }

        /// <summary>產生圓角矩形 Sprite (可九宮格縮放)。outline &gt; 0 時只畫外框。</summary>
        public static Sprite RoundedSprite(int size, int radius, float outline)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[size * size];
            float half = size * 0.5f;
            float inner = half - radius;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float qx = Mathf.Abs(x + 0.5f - half) - inner;
                    float qy = Mathf.Abs(y + 0.5f - half) - inner;
                    float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
                    float d = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f) - radius;
                    float alpha = Mathf.Clamp01(0.5f - d);
                    if (outline > 0f) alpha *= Mathf.Clamp01(d + outline + 0.5f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, false);
            float bd = Mathf.Min(radius + 2, size / 2 - 1);
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
                SpriteMeshType.FullRect, new Vector4(bd, bd, bd, bd));
        }
    }
}
