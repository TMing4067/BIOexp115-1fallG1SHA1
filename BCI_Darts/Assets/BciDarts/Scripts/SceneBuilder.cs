// 場景建構：執行時用程式碼蓋出整台飛鏢機、鏢靶、燈光、準心與攝影機。
// 座標約定：鏢靶中心 = 世界原點，靶面在 z = 0 平面並朝向 -Z；玩家/攝影機在 -Z 方向。
// 之後若要換成正式美術模型，只要替換這裡產生的物件即可，遊戲邏輯不受影響。
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace BciDarts
{
    public class SegmentView
    {
        public MeshRenderer renderer;
        public Material normal;
        public Material lit;
        /// <summary>取代 normal 的底色 (Cricket：目標黃色、其他灰色、封閉藍 / 紅)；null = 原本的顏色。</summary>
        public Material idle;
        /// <summary>取代 lit 的亮燈色 (Cricket 用白光)；null = 原本的亮燈色。</summary>
        public Material idleLit;
        /// <summary>本回合被命中、需保持亮燈。</summary>
        public bool held;
        /// <summary>沒有亮燈時應顯示的材質。</summary>
        public Material Rest { get { return idle != null ? idle : normal; } }
        /// <summary>沒有特效時應顯示的材質 (被命中的保持亮燈)。</summary>
        public Material Resting { get { return held ? Lit : Rest; } }
        /// <summary>被命中時的亮燈材質。</summary>
        public Material Lit { get { return idleLit != null ? idleLit : lit; } }
        /// <summary>由內而外的環別：0 內紅心、1 外紅心、2 內單倍、3 三倍、4 外單倍、5 雙倍。</summary>
        public int group;
    }

    /// <summary>機台上一顆可獨立變色的 LED。</summary>
    public class Led
    {
        public Material mat;
        public Color idle;
        /// <summary>一般主題的待機顏色 (深色主題時 idle 會換掉，切回時用這個還原)。</summary>
        public Color normalIdle;
        /// <summary>刷光順序 0~1 (環形燈：自正上方順時針；側邊燈：由下而上)。</summary>
        public float order;
    }

    public class SceneRefs
    {
        public Camera cam;
        public Transform board;
        public Transform dartRoot;
        public Transform crosshair;
        public Transform gazeDot;
        /// <summary>目標區 (準心)：半徑每幀由 SceneBuilder.SetZone 調整。</summary>
        public Transform zoneFill, zoneBrackets;
        public Mesh zoneFillMesh, zoneEdge;
        /// <summary>光暈目前畫出的高斯標準差 (相對半徑)；改變時才重算頂點透明度。</summary>
        public float zoneSigma = -1f;
        public Mesh[] zoneArcs, zoneArcShadows;
        public Transform[] zoneMarkers;
        public Material zoneGlowMat, zoneBracketMat;
        public readonly Dictionary<int, SegmentView> segments = new Dictionary<int, SegmentView>();
        public readonly List<Led> ringLeds = new List<Led>();
        public readonly List<Led> sideLeds = new List<Led>();
        public readonly List<Light> accentLights = new List<Light>();
        /// <summary>側邊補光平時的顏色與強度 (燈光秀結束時還原成這個；隨主題改變)。</summary>
        public readonly List<Color> accentColor = new List<Color>();
        public readonly List<float> accentIntensity = new List<float>();
        readonly List<Color> normalAccentColor = new List<Color>();
        readonly List<float> normalAccentIntensity = new List<float>();
        public Color NormalAccentColor(int i) { return normalAccentColor[i]; }
        public float NormalAccentIntensity(int i) { return normalAccentIntensity[i]; }
        public void AddAccent(Light l)
        {
            accentLights.Add(l);
            accentColor.Add(l.color); accentIntensity.Add(l.intensity);
            normalAccentColor.Add(l.color); normalAccentIntensity.Add(l.intensity);
        }
        /// <summary>機台外觀材質：一般主題 / 深色主題 (Cricket) 的顏色。</summary>
        public readonly List<ThemeMat> themed = new List<ThemeMat>();
        public bool darkTheme;
        public Material alertMat;
    }

    public class ThemeMat
    {
        public Material mat;
        public Color normal, dark;
        public float smoothness, metallic;   // 一般主題的光澤；深色主題時關掉 (否則反射環境光會呈灰色)
    }

    public static class SceneBuilder
    {
        public static SceneRefs Build(Transform root, Font font)
        {
            SceneRefs refs = new SceneRefs();
            SetupCameraAndLights(root, refs);
            BuildCabinet(root, refs);
            BuildBoard(root, refs, font);
            BuildCrosshair(root, refs);
            refs.dartRoot = new GameObject("Darts").transform;
            refs.dartRoot.SetParent(root, false);
            return refs;
        }

        // ---------------------------------------------------------------- 攝影機與燈光

        static void SetupCameraAndLights(Transform root, SceneRefs refs)
        {
            // 關掉場景裡原有的燈，改用自己的打光
            GameObject[] roots = SceneManager.GetActiveScene().GetRootGameObjects();
            for (int i = 0; i < roots.Length; i++)
            {
                if (roots[i].transform == root) continue;
                Light[] ls = roots[i].GetComponentsInChildren<Light>(true);
                for (int j = 0; j < ls.Length; j++) ls[j].enabled = false;
            }

            Camera cam = Camera.main;
            if (cam == null)
            {
                GameObject cgo = new GameObject("Main Camera");
                cgo.tag = "MainCamera";
                cam = cgo.AddComponent<Camera>();
            }
            if (cam.GetComponent<AudioListener>() == null) cam.gameObject.AddComponent<AudioListener>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.015f, 0.02f, 0.025f);
            cam.fieldOfView = 40f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 100f;
            refs.cam = cam;

            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.30f, 0.33f, 0.36f);
            RenderSettings.reflectionIntensity = 0.3f;

            Light key = NewLight(root, "Key Light", LightType.Directional, new Color(1f, 0.97f, 0.92f), 0.85f, 0f);
            key.transform.rotation = Quaternion.Euler(22f, -18f, 0f);

            Light boardLight = NewLight(root, "Board Light", LightType.Point, new Color(1f, 0.95f, 0.88f), 1.6f, 9f);
            boardLight.transform.position = new Vector3(0f, 1.4f, -2.6f);

            Light l1 = NewLight(root, "Accent L", LightType.Point, new Color(0.2f, 0.8f, 1f), 2.0f, 5f);
            l1.transform.position = new Vector3(-2.1f, 0f, -0.9f);
            Light l2 = NewLight(root, "Accent R", LightType.Point, new Color(0.2f, 0.8f, 1f), 2.0f, 5f);
            l2.transform.position = new Vector3(2.1f, 0f, -0.9f);
            refs.AddAccent(l1);
            refs.AddAccent(l2);
        }

        // 深色主題 (Cricket)：鏢靶以外的機台、牆面、燈條都變成黑色系，只剩鏢靶是亮的
        static readonly Color DarkLed = new Color(0.16f, 0.16f, 0.18f);
        static readonly Color DarkAccent = new Color(0.75f, 0.78f, 0.85f);
        const float DarkAccentScale = 0.18f;

        /// <summary>登記一個機台外觀材質的一般 / 深色主題顏色 (黑板的側牆也用這個)。</summary>
        public static Material Themed(SceneRefs refs, Material m, Color normal, Color dark)
        {
            ThemeMat t = new ThemeMat();
            t.mat = m; t.normal = normal; t.dark = dark;
            t.smoothness = Mats.GetGloss(m); t.metallic = Mats.GetMetallic(m);
            refs.themed.Add(t);
            return m;
        }

        /// <summary>切換機台外觀：dark = Cricket 用的黑色系；false = 原本的設計 (01)。鏢靶本身不在這裡處理。</summary>
        public static void ApplyTheme(SceneRefs refs, bool dark)
        {
            if (refs.darkTheme == dark) return;
            refs.darkTheme = dark;
            foreach (ThemeMat t in refs.themed)
            {
                Mats.SetColor(t.mat, dark ? t.dark : t.normal);
                Mats.SetGloss(t.mat, dark ? 0f : t.smoothness, dark ? 0f : t.metallic);
            }
            foreach (Led l in refs.ringLeds) { l.idle = dark ? DarkLed : l.normalIdle; Mats.SetColor(l.mat, l.idle); }
            foreach (Led l in refs.sideLeds) { l.idle = dark ? DarkLed : l.normalIdle; Mats.SetColor(l.mat, l.idle); }
            for (int i = 0; i < refs.accentLights.Count; i++)
            {
                Light l = refs.accentLights[i];
                refs.accentColor[i] = dark ? DarkAccent : refs.NormalAccentColor(i);
                refs.accentIntensity[i] = refs.NormalAccentIntensity(i) * (dark ? DarkAccentScale : 1f);
                l.color = refs.accentColor[i];
                l.intensity = refs.accentIntensity[i];
            }
        }

        static Light NewLight(Transform root, string name, LightType type, Color c, float intensity, float range)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(root, false);
            Light l = go.AddComponent<Light>();
            l.type = type;
            l.color = c;
            l.intensity = intensity;
            if (range > 0f) l.range = range;
            l.shadows = LightShadows.None;
            return l;
        }

        // ---------------------------------------------------------------- 飛鏢機機台

        static void BuildCabinet(Transform root, SceneRefs refs)
        {
            Transform cab = new GameObject("Cabinet").transform;
            cab.SetParent(root, false);

            // 每個材質都登記「一般 / 深色主題」兩種顏色 (ApplyTheme 切換)
            Color cWall = new Color(0.10f, 0.105f, 0.12f), cFloor = new Color(0.06f, 0.06f, 0.065f);
            Color cBody = new Color(0.085f, 0.09f, 0.10f), cDark = new Color(0.05f, 0.055f, 0.06f);
            Color cAlcove = new Color(0.05f, 0.12f, 0.16f), cPlate = new Color(0.07f, 0.17f, 0.22f);
            Color cAmber = new Color(1f, 0.62f, 0.18f);
            Material wall = Themed(refs, Mats.Lit(cWall, 0.1f), cWall, new Color(0.008f, 0.008f, 0.01f));
            Material floor = Themed(refs, Mats.Lit(cFloor, 0.4f), cFloor, new Color(0.006f, 0.006f, 0.007f));
            Material body = Themed(refs, Mats.Lit(cBody, 0.55f, 0.25f), cBody, new Color(0.02f, 0.02f, 0.022f));
            Material dark = Themed(refs, Mats.Lit(cDark, 0.6f, 0.3f), cDark, new Color(0.012f, 0.012f, 0.014f));
            Material alcove = Themed(refs, Mats.Lit(cAlcove, 0.45f, 0.1f), cAlcove, new Color(0.01f, 0.01f, 0.012f));
            Material plate = Themed(refs, Mats.Lit(cPlate, 0.6f, 0.2f), cPlate, new Color(0.03f, 0.03f, 0.034f));
            Material amber = Themed(refs, Mats.Unlit(cAmber), cAmber, new Color(0.13f, 0.13f, 0.14f));

            Box(cab, "Wall", new Vector3(0f, 1f, 1.7f), new Vector3(30f, 16f, 0.2f), wall);
            Box(cab, "Floor", new Vector3(0f, -5.2f, -4f), new Vector3(30f, 0.2f, 14f), floor);

            // 主機身：正面在 z = 0.12
            Box(cab, "Body", new Vector3(0f, -0.4f, 0.82f), new Vector3(4.6f, 9.4f, 1.4f), body);
            // 鏢靶後方的深青色面板 + 圓形底盤
            Box(cab, "Alcove", new Vector3(0f, 0.1f, 0.115f), new Vector3(3.6f, 4.4f, 0.02f), alcove);
            MeshObj(cab, "Plate", ProcMesh.Disc(1.76f, 72), plate, new Vector3(0f, 0f, 0.101f));

            // 環繞鏢靶的 LED 燈環 (48 顆，可逐顆變色)
            Color cyan = new Color(0.25f, 0.88f, 1f);
            const int nRing = 48;
            for (int i = 0; i < nRing; i++)
            {
                float a0 = i * 360f / nRing + 1.2f, a1 = (i + 1) * 360f / nRing - 1.2f;
                Material m = Mats.Unlit(cyan);
                MeshObj(cab, "RingLed" + i, ProcMesh.RingSector(1.57f, 1.67f, a0, a1, 3), m, new Vector3(0f, 0f, 0.096f));
                Led led = new Led();
                led.mat = m; led.idle = led.normalIdle = cyan; led.order = (float)i / nRing;
                refs.ringLeds.Add(led);
            }

            // 兩側的斜向 LED 燈柱 (每側 14 顆，由下而上)
            const int nSide = 14;
            for (int s = -1; s <= 1; s += 2)
            {
                for (int i = 0; i < nSide; i++)
                {
                    float y = -1.75f + i * 0.285f;
                    Material m = Mats.Unlit(cyan);
                    GameObject go = Box(cab, "SideLed", new Vector3(s * 2.03f, y, 0.085f), new Vector3(0.28f, 0.085f, 0.05f), m);
                    go.transform.localRotation = Quaternion.Euler(0f, 0f, s * -24f);
                    Led led = new Led();
                    led.mat = m; led.idle = led.normalIdle = cyan; led.order = (float)i / (nSide - 1);
                    refs.sideLeds.Add(led);
                }
                Box(cab, "Pillar", new Vector3(s * 2.55f, -0.4f, 0.2f), new Vector3(0.6f, 9.4f, 1.9f), dark);
                Box(cab, "PillarLine", new Vector3(s * 2.25f, -0.4f, -0.755f), new Vector3(0.025f, 9.4f, 0.025f), amber);
            }

            // 上方遮簷與下方控制台 (琥珀色細線點綴)
            Box(cab, "Canopy", new Vector3(0f, 3.25f, -0.1f), new Vector3(4.6f, 1.5f, 1.3f), dark);
            Box(cab, "CanopyLine", new Vector3(0f, 2.49f, -0.74f), new Vector3(4.4f, 0.03f, 0.03f), amber);
            Box(cab, "Console", new Vector3(0f, -3.65f, -0.25f), new Vector3(4.6f, 3.1f, 2.1f), dark);
            Box(cab, "ConsoleLine", new Vector3(0f, -2.11f, -1.29f), new Vector3(4.4f, 0.03f, 0.03f), amber);
            Box(cab, "AlcoveLineTop", new Vector3(0f, 2.29f, 0.1f), new Vector3(3.6f, 0.025f, 0.02f), amber);
            Box(cab, "AlcoveLineBottom", new Vector3(0f, -2.09f, 0.1f), new Vector3(3.6f, 0.025f, 0.02f), amber);
        }

        static GameObject Box(Transform parent, string name, Vector3 pos, Vector3 size, Material m)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            Collider col = go.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = size;
            go.GetComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }

        static MeshRenderer MeshObj(Transform parent, string name, Mesh mesh, Material m, Vector3 localPos)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = m;
            return r;
        }

        // ---------------------------------------------------------------- 鏢靶

        static void BuildBoard(Transform root, SceneRefs refs, Font font)
        {
            Transform board = new GameObject("Board").transform;
            board.SetParent(root, false);
            refs.board = board;

            // 一般狀態 (受光) 與亮燈狀態 (自發光) 的四種顏色
            Material black = Mats.Lit(new Color(0.075f, 0.075f, 0.085f), 0.35f);
            Material cream = Mats.Lit(new Color(0.88f, 0.85f, 0.72f), 0.3f);
            Material red = Mats.Lit(new Color(0.82f, 0.10f, 0.12f), 0.4f);
            Material green = Mats.Lit(new Color(0.05f, 0.52f, 0.22f), 0.4f);
            Material blackLit = Mats.Unlit(new Color(0.55f, 0.78f, 1f));
            Material creamLit = Mats.Unlit(new Color(1f, 0.98f, 0.82f));
            refs.alertMat = Mats.Unlit(new Color(1f, 0.16f, 0.13f));
            Material redLit = Mats.Unlit(new Color(1f, 0.55f, 0.5f));
            Material greenLit = Mats.Unlit(new Color(0.55f, 1f, 0.65f));

            Material backing = Mats.Lit(new Color(0.025f, 0.025f, 0.03f), 0.2f);
            Material bezel = Mats.Lit(new Color(0.12f, 0.13f, 0.14f), 0.7f, 0.5f);

            // 黑色底板 (含數字圈) 與外框
            MeshObj(board, "Backing", ProcMesh.Disc(Board.RNumberRing, 72), backing, new Vector3(0f, 0f, 0.006f));
            MeshObj(board, "Bezel", ProcMesh.RingSector(Board.RNumberRing, 1.5f, 0f, 360f, 72), bezel, Vector3.zero);
            MeshObj(board, "BezelSide", ProcMesh.Tube(1.5f, 0f, 0.12f, 72), bezel, Vector3.zero);

            const float g = 0.007f;   // 分區之間的徑向縫隙
            const float ga = 0.45f;   // 分區之間的角度縫隙 (度)
            for (int i = 0; i < 20; i++)
            {
                float a0 = i * 18f - 9f + ga, a1 = i * 18f + 9f - ga;
                bool dark = i % 2 == 0;
                Material single = dark ? black : cream, singleLit = dark ? blackLit : creamLit;
                Material ring = dark ? red : green, ringLit = dark ? redLit : greenLit;

                AddSegment(refs, board, Board.SegmentId(i, Ring.InnerSingle),
                    ProcMesh.RingSector(Board.ROuterBull + g, Board.RTripleIn - g, a0, a1, 6), single, singleLit);
                AddSegment(refs, board, Board.SegmentId(i, Ring.Triple),
                    ProcMesh.RingSector(Board.RTripleIn + g, Board.RTripleOut - g, a0, a1, 6), ring, ringLit);
                AddSegment(refs, board, Board.SegmentId(i, Ring.OuterSingle),
                    ProcMesh.RingSector(Board.RTripleOut + g, Board.RDoubleIn - g, a0, a1, 6), single, singleLit);
                AddSegment(refs, board, Board.SegmentId(i, Ring.Double),
                    ProcMesh.RingSector(Board.RDoubleIn + g, Board.RDouble, a0, a1, 6), ring, ringLit);
            }
            AddSegment(refs, board, Board.OuterBullId,
                ProcMesh.RingSector(Board.RInnerBull + g, Board.ROuterBull - g, 0f, 360f, 40), red, redLit);
            AddSegment(refs, board, Board.InnerBullId,
                ProcMesh.Disc(Board.RInnerBull, 28), black, blackLit);

            BuildNumbers(board, font);
        }

        static void AddSegment(SceneRefs refs, Transform board, int id, Mesh mesh, Material normal, Material lit)
        {
            SegmentView v = new SegmentView();
            v.renderer = MeshObj(board, "Seg" + id, mesh, normal, Vector3.zero);
            v.normal = normal;
            v.lit = lit;
            v.group = id == Board.InnerBullId ? 0 : id == Board.OuterBullId ? 1 : 2 + id % 4;
            refs.segments[id] = v;
        }

        static void BuildNumbers(Transform board, Font font)
        {
            const float scale = 0.002f;
            GameObject cgo = new GameObject("Numbers", typeof(Canvas));
            Canvas canvas = cgo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            RectTransform crt = (RectTransform)cgo.transform;
            crt.SetParent(board, false);
            crt.localPosition = new Vector3(0f, 0f, -0.004f);
            crt.localScale = Vector3.one * scale;
            crt.sizeDelta = new Vector2(1600f, 1600f);

            for (int i = 0; i < 20; i++)
            {
                float a = i * 18f * Mathf.Deg2Rad;
                GameObject tgo = new GameObject("N" + Board.Numbers[i], typeof(RectTransform));
                RectTransform rt = (RectTransform)tgo.transform;
                rt.SetParent(crt, false);
                rt.sizeDelta = new Vector2(300f, 160f);
                rt.anchoredPosition = new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * (1.18f / scale);
                Text t = tgo.AddComponent<Text>();
                t.font = font;
                t.fontSize = 108;
                t.fontStyle = FontStyle.Bold;
                t.alignment = TextAnchor.MiddleCenter;
                t.horizontalOverflow = HorizontalWrapMode.Overflow;
                t.verticalOverflow = VerticalWrapMode.Overflow;
                t.color = new Color(0.96f, 0.96f, 0.9f);
                t.raycastTarget = false;
                t.text = Board.Numbers[i].ToString();
            }
        }

        // ---------------------------------------------------------------- 準心

        // 目標區外觀 (參考 FF7 Remake 的射飛鏢)，單位皆為靶面單位
        static readonly Color ZoneCyan = new Color(0.2f, 0.85f, 1f);
        const float GlowAlpha = 0.45f;       // 光暈中心 (落點機率最高處) 與邊緣亮線的不透明度
        const float GlowFloor = 0.12f;       // 光暈在圈緣附近的最低相對亮度，讓整個範圍都看得到
        const float GlowFeather = 0.03f;     // 光暈向外淡出的寬度
        const float BracketWidth = 0.011f;   // 外圈細線寬度
        const float BracketGap = 13f;        // 外圈在斜角處的缺口 (度，單側)
        const float BracketSpin = 12f;       // 外圈旋轉速度 (度/秒)

        /// <summary>
        /// 準心 = 目標區，由內而外：
        ///   黃綠色小圈 + 四個刻度 = 瞄準點 (圈中心)；
        ///   青色光暈 = 誤差範圍：亮度依落點的高斯分布由中心向外變暗，邊緣亮線 = 落點不會超出的半徑；
        ///   四段細弧 + 斜角的內指三角形 = 外圈，緩慢旋轉，顏色隨專注度由橘變青。
        /// 半徑與顏色每幀由 SetZone 更新。
        /// </summary>
        static void BuildCrosshair(Transform root, SceneRefs refs)
        {
            refs.zoneGlowMat = Mats.Overlay(new Color(ZoneCyan.r, ZoneCyan.g, ZoneCyan.b, GlowAlpha));
            refs.zoneBracketMat = Mats.Overlay(new Color(0.85f, 0.97f, 1f, 0.95f));
            Material bracketMat = refs.zoneBracketMat;
            Material reticleMat = Mats.Overlay(new Color(0.82f, 1f, 0.3f, 1f));
            Material shadowMat = Mats.Overlay(new Color(0f, 0.02f, 0.05f, 0.45f));
            // 繪製順序固定 (光暈 → 描邊 → 細弧 → 瞄準點)，且一律畫在靶面數字 (佇列 3000) 之後。
            // 不靠 z 的微小差距：半透明物件依包圍盒中心距離排序，瞄準點偏離中心時會排錯。
            refs.zoneGlowMat.renderQueue = 3001;
            shadowMat.renderQueue = 3002;
            refs.zoneBracketMat.renderQueue = 3003;
            reticleMat.renderQueue = 3004;
            Material dotMat = Mats.Overlay(new Color(1f, 1f, 1f, 0.55f));

            Transform ch = new GameObject("Crosshair").transform;
            ch.SetParent(root, false);
            // 由後到前 (z 越負越靠近攝影機)：光暈 → 外圈 → 瞄準點
            refs.zoneFillMesh = ProcMesh.RingedDisc(12, 64);
            refs.zoneFill = MeshObj(ch, "ZoneFill", refs.zoneFillMesh, refs.zoneGlowMat, new Vector3(0f, 0f, 0.003f)).transform;
            refs.zoneEdge = ProcMesh.RingAlpha(ProcMesh.RingSector(0.99f, 1f, 0f, 360f, 72), 1f, 0f);
            MeshObj(ch, "ZoneEdge", refs.zoneEdge, refs.zoneGlowMat, new Vector3(0f, 0f, 0.002f));

            refs.zoneBrackets = new GameObject("Brackets").transform;
            refs.zoneBrackets.SetParent(ch, false);
            refs.zoneBrackets.localPosition = new Vector3(0f, 0f, 0.001f);
            refs.zoneArcs = new Mesh[4];
            refs.zoneArcShadows = new Mesh[4];
            refs.zoneMarkers = new Transform[4];
            Mesh tri = ProcMesh.Triangle(0.042f, 0.034f);
            // 細弧後面墊一圈半透明深色描邊 (shadowMat)，在米白色分區上也看得清楚
            for (int k = 0; k < 4; k++)
            {
                refs.zoneArcShadows[k] = ProcMesh.RingSector(0.99f, 1f, 0f, 1f, 16);
                MeshObj(refs.zoneBrackets, "ArcShadow" + k, refs.zoneArcShadows[k], shadowMat, new Vector3(0f, 0f, 0.0005f));
                refs.zoneArcs[k] = ProcMesh.RingSector(0.99f, 1f, 0f, 1f, 16);
                MeshObj(refs.zoneBrackets, "Arc" + k, refs.zoneArcs[k], bracketMat, Vector3.zero);
                refs.zoneMarkers[k] = MeshObj(refs.zoneBrackets, "Marker" + k, tri, bracketMat, Vector3.zero).transform;
                refs.zoneMarkers[k].localRotation = Quaternion.Euler(0f, 0f, -(45f + 90f * k));   // 尖端朝圓心
            }

            Transform reticle = new GameObject("Reticle").transform;
            reticle.SetParent(ch, false);
            MeshObj(reticle, "Ring", ProcMesh.RingSector(0.044f, 0.056f, 0f, 360f, 40), reticleMat, Vector3.zero);
            Mesh tickV = ProcMesh.Quad(0.009f, 0.026f), tickH = ProcMesh.Quad(0.026f, 0.009f);
            MeshObj(reticle, "U", tickV, reticleMat, new Vector3(0f, 0.075f, 0f));
            MeshObj(reticle, "D", tickV, reticleMat, new Vector3(0f, -0.075f, 0f));
            MeshObj(reticle, "L", tickH, reticleMat, new Vector3(-0.075f, 0f, 0f));
            MeshObj(reticle, "R", tickH, reticleMat, new Vector3(0.075f, 0f, 0f));
            MeshObj(reticle, "Center", ProcMesh.Disc(0.008f, 12), reticleMat, Vector3.zero);
            refs.crosshair = ch;
            SetZone(refs, 0.1f, ZoneCyan, 0.4f);

            // 原始視線位置 (尚未加上晃動/抖動)，方便除錯與校正
            Transform dot = new GameObject("GazeDot").transform;
            dot.SetParent(root, false);
            MeshObj(dot, "Dot", ProcMesh.Disc(0.018f, 16), dotMat, Vector3.zero);
            refs.gazeDot = dot;
        }

        /// <summary>設定目標區半徑 (靶面單位，= 飛鏢可能落點的範圍) 與外圈顏色。
        /// 光暈依半徑縮放；外圈與光暈邊緣的線寬固定，不隨半徑變粗變細。
        /// sigmaFraction = 落點標準差 / 半徑 (DartsGame.landingSigma)，光暈亮度照同一個高斯分布畫。</summary>
        public static void SetZone(SceneRefs refs, float radius, Color bracket, float sigmaFraction)
        {
            float r = Mathf.Max(radius, 0.01f);
            refs.zoneFill.localScale = new Vector3(r, r, 1f);
            float s = Mathf.Max(0.01f, sigmaFraction);
            if (Mathf.Abs(s - refs.zoneSigma) > 1e-4f)
            {
                refs.zoneSigma = s;
                ProcMesh.SetRadialAlpha(refs.zoneFillMesh,
                    d => GlowFloor + (1f - GlowFloor) * Mathf.Exp(-d * d / (2f * s * s)));
            }
            ProcMesh.SetRingSector(refs.zoneEdge, r, r + GlowFeather, 0f, 360f);

            float R = r * 1.45f + 0.07f;    // 外圈約為光暈的 1.6 倍 (同 FF7R)，圈很小時也在瞄準點外側
            for (int k = 0; k < 4; k++)
            {
                float mid = 45f + 90f * k;  // 三角形在斜角，細弧在兩個三角形之間
                ProcMesh.SetRingSector(refs.zoneArcs[k], R - BracketWidth, R, mid + BracketGap, mid + 90f - BracketGap);
                ProcMesh.SetRingSector(refs.zoneArcShadows[k], R - BracketWidth - 0.006f, R + 0.006f,
                                       mid + BracketGap - 1.5f, mid + 90f - BracketGap + 1.5f);
                float a = mid * Mathf.Deg2Rad;
                refs.zoneMarkers[k].localPosition = new Vector3(Mathf.Sin(a) * R, Mathf.Cos(a) * R, 0f);
            }
            refs.zoneBrackets.localRotation = Quaternion.Euler(0f, 0f, -Time.time * BracketSpin);
            Mats.SetColor(refs.zoneBracketMat, new Color(bracket.r, bracket.g, bracket.b, 0.95f));
        }
    }
}
