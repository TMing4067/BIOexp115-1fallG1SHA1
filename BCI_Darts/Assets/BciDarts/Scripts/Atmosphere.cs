// 氛圍：程式產生的 URP 全域 Volume (Bloom、Vignette、ColorAdjustments、DepthOfField) 與靶上方的聚光燈。
//   基本調性 (隨時)：輕微 Bloom、偏暗偏暖、輕微暗角。
//   心跳 (只在使用 ECG 心跳的控制模式、比賽中)：每次心跳暗角短暫加深並泛紅、畫面微暗、輕微鼓起與色差
//         (0.15 秒升、0.35 秒回落，之後再一下較小的「咚」)，BPM 越高越明顯。(試玩後加強：原本只有暗角 0.06)
//   心流 (只在使用 EEG 專注度的控制模式、比賽進行中)：專注度 (指數平滑 1.5 秒) 越高，暗角越大越深、
//         畫面去飽和、景深讓靶後方的背景變模糊 (靶面保持清晰)、背景音樂低通 (22 kHz → 約 1.5 kHz)。
//         EEG 校正、選單、結算時全部關閉並固定在基本調性 (校正時畫面不能隨專注度改變)。
//   這是神經回饋迴圈，預設強度保守；每個效果都能在 Inspector 個別關閉。
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace BciDarts
{
    public class Atmosphere : MonoBehaviour
    {
        [Header("基本調性")]
        public bool enableBloom = true;
        [Range(0f, 3f)] public float bloomIntensity = 0.55f;
        [Range(0f, 2f)] public float bloomThreshold = 0.85f;
        public bool enableVignette = true;
        [Range(0f, 0.6f)] public float baseVignette = 0.26f;
        public bool enableColorGrade = true;
        [Tooltip("曝光補償 (負 = 偏暗)")]
        [Range(-1f, 1f)] public float postExposure = -0.12f;
        [Tooltip("色調 (偏暖)")]
        public Color warmFilter = new Color(1f, 0.95f, 0.88f);
        public bool enableBoardSpot = true;
        [Range(0f, 10f)] public float boardSpotIntensity = 2.2f;

        [Header("心跳 (使用 ECG 心跳的控制模式)")]
        public bool enableHeartPulse = true;
        [Tooltip("60 BPM 時每次心跳暗角加深多少")]
        [Range(0f, 0.4f)] public float heartVignette = 0.15f;
        [Tooltip("心跳時暗角泛紅的顏色")]
        public Color heartColor = new Color(0.5f, 0.02f, 0.05f);
        [Tooltip("暗角泛紅的程度 (0 = 不變色)")]
        [Range(0f, 1f)] public float heartColorAmount = 0.85f;
        [Tooltip("60 BPM 時每次心跳畫面變暗多少 (曝光，負值)")]
        [Range(-1f, 0f)] public float heartExposure = -0.22f;
        [Tooltip("60 BPM 時每次心跳畫面鼓起的程度 (鏡頭變形)")]
        [Range(0f, 0.4f)] public float heartBulge = 0.1f;
        [Tooltip("60 BPM 時每次心跳的色差")]
        [Range(0f, 1f)] public float heartAberration = 0.25f;
        [Tooltip("主心跳後再一下較小的「咚」(lub-dub)")]
        public bool heartDoubleBeat = true;
        [Tooltip("BPM 倍率的上限 (60 BPM = 1、120 BPM = 2)")]
        [Range(1f, 4f)] public float heartMaxScale = 2.2f;

        [Header("心流 (使用 EEG 專注度的控制模式，比賽進行中)")]
        public bool enableFlow = true;
        [Tooltip("心流效果總強度 0～1 (神經回饋：預設保守)")]
        [Range(0f, 1f)] public float flowStrength = 0.5f;
        [Tooltip("專注度的平滑時間常數 (秒)")]
        public float flowSmoothing = 1.5f;
        public bool flowVignetteOn = true;
        [Tooltip("完全專注 (強度 1) 時暗角增加多少")]
        [Range(0f, 0.5f)] public float flowVignette = 0.28f;
        public bool flowDesaturateOn = true;
        [Tooltip("完全專注 (強度 1) 時飽和度降低多少 (-100 = 黑白)")]
        [Range(-100f, 0f)] public float flowSaturation = -40f;
        public bool flowBlurOn = true;
        [Tooltip("景深開始模糊的距離 (公尺)：靶在 6.2 公尺，大於此值才模糊，靶面保持清晰")]
        public float blurStart = 6.7f;
        public bool flowLowpassOn = true;
        [Tooltip("完全專注 (強度 1) 時音樂低通的截止頻率 (Hz)")]
        public float lowpassMin = 1500f;

        Volume volume;
        Bloom bloom;
        Vignette vignette;
        ColorAdjustments color;
        DepthOfField dof;
        LensDistortion lens;
        ChromaticAberration aberration;
        Light spot;
        MusicPlayer music;
        float smoothFocus = -1f, lastBeat = -99f, beatScale = 1f;

        /// <summary>目前心流強度 (0～1，測試與報告用)。</summary>
        public float FlowAmount { get; private set; }
        /// <summary>目前心跳脈動 (0 = 沒有；60 BPM 的主心跳高峰 = 1，測試用)。</summary>
        public float HeartPulse { get; private set; }

        public void Init(Camera cam, MusicPlayer m)
        {
            music = m;
            // 主攝影機打開後製特效與深度貼圖 (景深需要)；管線資產打開 HDR (Bloom)
            UniversalAdditionalCameraData data = cam.GetUniversalAdditionalCameraData();
            if (data != null)
            {
                data.renderPostProcessing = true;
                data.requiresDepthTexture = true;
            }
            cam.allowHDR = true;
            UniversalRenderPipelineAsset urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp != null)
            {
                urp.supportsHDR = true;
                urp.supportsCameraDepthTexture = true;
            }

            GameObject go = new GameObject("Atmosphere Volume");
            go.transform.SetParent(transform, false);
            volume = go.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 10f;
            VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
            volume.profile = profile;
            bloom = profile.Add<Bloom>(true);
            vignette = profile.Add<Vignette>(true);
            color = profile.Add<ColorAdjustments>(true);
            dof = profile.Add<DepthOfField>(true);
            dof.mode.Override(DepthOfFieldMode.Gaussian);
            dof.highQualitySampling.Override(true);
            lens = profile.Add<LensDistortion>(true);
            aberration = profile.Add<ChromaticAberration>(true);
            vignette.color.Override(Color.black);
            vignette.rounded.Override(false);

            // 靶上方一盞聚光燈
            GameObject sg = new GameObject("Board Spot");
            sg.transform.SetParent(transform, false);
            sg.transform.position = new Vector3(0f, 2.8f, -2.4f);
            sg.transform.rotation = Quaternion.LookRotation(new Vector3(0f, 0f, 0f) - sg.transform.position);
            spot = sg.AddComponent<Light>();
            spot.type = LightType.Spot;
            spot.color = new Color(1f, 0.92f, 0.8f);
            spot.range = 8f;
            spot.spotAngle = 52f;
            spot.innerSpotAngle = 30f;
            spot.shadows = LightShadows.None;
            Apply(0f, 0f);
        }

        /// <summary>BPM → 心跳效果的倍率：60 BPM = 1、120 BPM = 2，上限 heartMaxScale。</summary>
        public float BpmScale(float bpm) { return Mathf.Clamp(bpm / 60f, 0.5f, heartMaxScale); }

        /// <summary>心跳 (只在 heartOn 時由遊戲呼叫)。</summary>
        public void Beat(float bpm)
        {
            lastBeat = Time.unscaledTime;
            beatScale = BpmScale(bpm);
        }

        /// <summary>
        /// 每幀由遊戲呼叫。flowActive = 比賽進行中、使用 EEG 專注度、沒有在校正；heartActive = 比賽中、使用 ECG 心跳。
        /// focus = 遊戲使用的專注度 (0～1)。
        /// </summary>
        public void Tick(bool flowActive, bool heartActive, float focus)
        {
            float dt = Time.unscaledDeltaTime;
            if (smoothFocus < 0f) smoothFocus = focus;
            smoothFocus += (focus - smoothFocus) * (1f - Mathf.Exp(-dt / Mathf.Max(0.05f, flowSmoothing)));
            FlowAmount = enableFlow && flowActive ? Mathf.Clamp01(flowStrength) * Mathf.Clamp01(smoothFocus) : 0f;

            float pulse = 0f;
            if (enableHeartPulse && heartActive)
            {
                float t = Time.unscaledTime - lastBeat;
                float env = t < 0f ? 0f : t < 0.15f ? Mathf.SmoothStep(0f, 1f, t / 0.15f)
                          : t < 0.5f ? 1f - Mathf.SmoothStep(0f, 1f, (t - 0.15f) / 0.35f) : 0f;
                // 第二下 (咚)：主心跳後 0.2 秒，較小較短
                if (heartDoubleBeat)
                {
                    float u = t - 0.2f;
                    float dub = u < 0f ? 0f : u < 0.08f ? Mathf.SmoothStep(0f, 1f, u / 0.08f)
                              : u < 0.3f ? 1f - Mathf.SmoothStep(0f, 1f, (u - 0.08f) / 0.22f) : 0f;
                    env = Mathf.Max(env, 0.45f * dub);
                }
                pulse = beatScale * env;
            }
            HeartPulse = pulse;
            Apply(FlowAmount, pulse);
        }

        /// <summary>pulse = 心跳脈動 (60 BPM 主心跳高峰 = 1，BPM 越高越大)。</summary>
        void Apply(float flow, float pulse)
        {
            if (volume == null) return;
            float heat = Mathf.Clamp01(pulse * 0.8f);   // 泛紅程度
            bloom.active = enableBloom;
            bloom.intensity.Override(bloomIntensity);
            bloom.threshold.Override(bloomThreshold);
            bloom.scatter.Override(0.6f);

            vignette.active = enableVignette || pulse > 0f || (flowVignetteOn && flow > 0f);
            float v = (enableVignette ? baseVignette : 0f) + (flowVignetteOn ? flowVignette * flow : 0f) + heartVignette * pulse;
            vignette.color.Override(Color.Lerp(Color.black, heartColor, heartColorAmount * heat));
            vignette.intensity.Override(Mathf.Clamp01(v));
            vignette.smoothness.Override(Mathf.Clamp01(0.35f + (flowVignetteOn ? 0.2f * flow : 0f)));

            color.active = enableColorGrade || (flowDesaturateOn && flow > 0f);
            color.postExposure.Override((enableColorGrade ? postExposure : 0f) + heartExposure * Mathf.Min(pulse, 1.5f));
            if (pulse > 0f) color.active = true;

            lens.active = pulse > 0.001f && heartBulge > 0f;
            lens.intensity.Override(Mathf.Clamp(heartBulge * pulse, 0f, 0.5f));
            aberration.active = pulse > 0.001f && heartAberration > 0f;
            aberration.intensity.Override(Mathf.Clamp01(heartAberration * pulse));
            color.colorFilter.Override(enableColorGrade ? warmFilter : Color.white);
            color.saturation.Override(flowDesaturateOn ? flowSaturation * flow : 0f);

            bool blur = flowBlurOn && flow > 0.02f;
            dof.active = blur;
            if (blur)
            {
                dof.gaussianStart.Override(blurStart);
                dof.gaussianEnd.Override(Mathf.Lerp(40f, blurStart + 3f, flow));
                dof.gaussianMaxRadius.Override(Mathf.Lerp(0.5f, 1.5f, flow));
            }

            if (spot != null)
            {
                spot.enabled = enableBoardSpot;
                spot.intensity = boardSpotIntensity;
            }
            if (music != null)
            {
                // 22 kHz → lowpassMin，依強度以對數內插 (聽感較線性)
                float cutoff = flowLowpassOn && flow > 0f ? 22000f * Mathf.Pow(lowpassMin / 22000f, flow) : 22000f;
                music.SetLowpass(cutoff);
            }
        }
    }
}
