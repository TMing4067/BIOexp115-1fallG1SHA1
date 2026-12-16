// 飛鏢：由基本幾何體組成的 3D 模型 + 拋物線飛行 + 命中後的震動。
// 模型原點在鏢尖，鏢身沿本地 -Z 延伸，所以把物件放在命中點就會「插」在靶上。
using System.Collections;
using UnityEngine;

namespace BciDarts
{
    public class Dart : MonoBehaviour
    {
        Quaternion restRotation;

        public static Dart Create(Transform parent, Color barrelColor, Color flightColor)
        {
            GameObject go = new GameObject("Dart");
            go.transform.SetParent(parent, false);
            Dart d = go.AddComponent<Dart>();

            Material metal = Mats.Lit(new Color(0.75f, 0.75f, 0.78f), 0.85f, 0.9f);
            Material barrel = Mats.Lit(barrelColor, 0.8f, 0.6f);
            Material grip = Mats.Lit(new Color(0.85f, 0.7f, 0.25f), 0.8f, 0.8f);
            Material shaft = Mats.Lit(new Color(0.12f, 0.12f, 0.14f), 0.5f, 0f);
            Material flight = Mats.Lit(flightColor, 0.4f, 0f);

            Cyl(go.transform, "Tip", -0.07f, 0.07f, 0.014f, metal);
            Cyl(go.transform, "Barrel", -0.28f, 0.15f, 0.055f, barrel);
            Cyl(go.transform, "Grip", -0.16f, 0.02f, 0.062f, grip);
            Cyl(go.transform, "Shaft", -0.55f, 0.13f, 0.024f, shaft);

            Mesh fin = ProcMesh.Fin(0.28f, 0.11f);
            for (int i = 0; i < 4; i++)
            {
                GameObject f = new GameObject("Fin" + i);
                f.transform.SetParent(go.transform, false);
                f.transform.localPosition = new Vector3(0f, 0f, -0.60f);
                f.transform.localRotation = Quaternion.Euler(0f, 0f, i * 90f + 45f);
                f.AddComponent<MeshFilter>().sharedMesh = fin;
                f.AddComponent<MeshRenderer>().sharedMaterial = flight;
            }
            return d;
        }

        static void Cyl(Transform parent, string name, float zCenter, float halfLength, float diameter, Material m)
        {
            GameObject c = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            c.name = name;
            Collider col = c.GetComponent<Collider>();
            if (col != null) Destroy(col);
            c.transform.SetParent(parent, false);
            c.transform.localPosition = new Vector3(0f, 0f, zCenter);
            c.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            c.transform.localScale = new Vector3(diameter, halfLength, diameter);
            c.GetComponent<MeshRenderer>().sharedMaterial = m;
        }

        /// <summary>沿拋物線從 from 飛到 to。arc = 拋物線最高點比直線高出多少。</summary>
        public IEnumerator Fly(Vector3 from, Vector3 to, float duration, float arc)
        {
            float u = 0f;
            Vector3 delta = to - from;
            while (u < 1f)
            {
                u = Mathf.Min(1f, u + Time.deltaTime / Mathf.Max(0.01f, duration));
                Vector3 p = from + delta * u;
                p.y += arc * 4f * u * (1f - u);
                Vector3 vel = delta + Vector3.up * (arc * 4f * (1f - 2f * u));
                transform.position = p;
                if (vel.sqrMagnitude > 1e-6f) transform.rotation = Quaternion.LookRotation(vel.normalized);
                yield return null;
            }
            // 鏢尖略微插入靶面，鏢身帶一點隨機傾角
            transform.position = to + Vector3.forward * 0.04f;
            restRotation = Quaternion.LookRotation(
                new Vector3(Random.Range(-0.07f, 0.07f), Random.Range(-0.24f, -0.08f), 1f).normalized);
            transform.rotation = restRotation;
        }

        /// <summary>命中後以鏢尖為支點的阻尼震動。</summary>
        public IEnumerator Wobble()
        {
            float t = 0f;
            while (t < 0.7f)
            {
                t += Time.deltaTime;
                float ang = 10f * Mathf.Exp(-7f * t) * Mathf.Sin(55f * t);
                transform.rotation = restRotation * Quaternion.Euler(ang, ang * 0.35f, 0f);
                yield return null;
            }
            transform.rotation = restRotation;
        }
    }
}
