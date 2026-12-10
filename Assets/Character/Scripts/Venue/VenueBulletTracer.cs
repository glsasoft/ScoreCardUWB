using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.Character
{
    /// <summary>
    /// 射击弹道的飞行表现：一条从枪口飞向目标的短光线。只是视觉，不产生任何业务行为。
    /// 飞行时长限制在 MaxFlightSec 以内，受击表现由调用方等到命中时刻再播。
    /// </summary>
    public class VenueBulletTracer : MonoBehaviour
    {
        const float Speed = 70f;
        const float MinFlightSec = 0.05f;
        public const float MaxFlightSec = 0.2f;
        const float TracerLength = 3f;
        const float Width = 0.3f;
        const int MaxActive = 32;

        sealed class Bullet
        {
            public LineRenderer line;
            public Vector3 from;
            public Vector3 to;
            public float elapsed;
            public float duration;
        }

        static VenueBulletTracer s_Instance;
        static Material s_Material;

        readonly List<Bullet> _active = new List<Bullet>(MaxActive);
        readonly Stack<Bullet> _pool = new Stack<Bullet>(MaxActive);

        public static VenueBulletTracer Instance
        {
            get
            {
                if (s_Instance == null)
                {
                    var go = new GameObject("VenueBulletTracer");
                    DontDestroyOnLoad(go);
                    s_Instance = go.AddComponent<VenueBulletTracer>();
                }

                return s_Instance;
            }
        }

        /// <summary>发射一发弹道，返回飞行时长（秒）；数量到上限时不画并返回 0。</summary>
        public float Fire(Vector3 from, Vector3 to, bool red)
        {
            Vector3 d = to - from;
            float dist = d.magnitude;
            if (dist < 0.3f || _active.Count >= MaxActive)
                return 0f;

            Bullet b = _pool.Count > 0 ? _pool.Pop() : Create();
            b.from = from;
            b.to = to;
            b.elapsed = 0f;
            b.duration = Mathf.Clamp(dist / Speed, MinFlightSec, MaxFlightSec);

            Color c = red ? new Color(1f, 0.35f, 0.25f) : new Color(0.3f, 0.7f, 1f);
            b.line.startColor = new Color(c.r, c.g, c.b, 0.45f);
            b.line.endColor = Color.Lerp(c, Color.white, 0.6f);
            b.line.gameObject.SetActive(true);
            SetPoints(b, 0f);
            _active.Add(b);
            return b.duration;
        }

        Bullet Create()
        {
            if (s_Material == null)
                s_Material = new Material(Shader.Find("Sprites/Default"));

            var go = new GameObject("Tracer");
            go.transform.SetParent(transform, false);
            var line = go.AddComponent<LineRenderer>();
            line.sharedMaterial = s_Material;
            line.positionCount = 2;
            line.useWorldSpace = true;
            line.startWidth = Width;
            line.endWidth = Width;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            return new Bullet { line = line };
        }

        void Update()
        {
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                Bullet b = _active[i];
                b.elapsed += Time.deltaTime;
                if (b.elapsed >= b.duration)
                {
                    b.line.gameObject.SetActive(false);
                    _active.RemoveAt(i);
                    _pool.Push(b);
                    continue;
                }

                SetPoints(b, b.elapsed / b.duration);
            }
        }

        // 头部从枪口飞到目标，尾部落后一段固定长度，起飞和落地时被截断在线段内
        static void SetPoints(Bullet b, float t)
        {
            Vector3 d = b.to - b.from;
            float dist = d.magnitude;
            Vector3 dir = d / dist;
            float head = dist * t;
            float tail = Mathf.Max(0f, head - TracerLength);
            b.line.SetPosition(0, b.from + dir * tail);
            b.line.SetPosition(1, b.from + dir * head);
        }
    }
}
