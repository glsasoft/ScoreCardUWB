using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 穿墙审计：每帧拿角色实际渲染位置对照真实碰撞体（Obstacles 层）与无碰撞体的障碍箱，
    /// 一段连续贴近（中心离障碍小于 BodyRadiusM）记一行 wall 到会话日志，含最近距离、是否进入、是否穿过。
    /// </summary>
    public sealed class UwbWallAudit : IDisposable
    {
        const float BodyRadiusM = 0.25f;
        const float ProbeHeightM = 0.25f;
        const string ObstructPrefix = "s_slg_obstruct";
        const int MaxConsoleWarnings = 40;

        sealed class Episode
        {
            public bool active;
            public long startMs;
            public long endMs;
            public int frames;
            public float minDist;
            public Vector2 minAt;
            public string minName;
            public bool inside;
            public bool crossed;
            public string crossName;
            public Vector2 crossFrom;
            public Vector2 crossTo;
        }

        readonly VenuePlayerSync _sync;
        readonly VenueSpace _space;
        readonly UwbSessionTrace _trace;
        readonly int _mask = 1 << Layer.Obstacles;
        readonly Collider[] _hits = new Collider[32];
        readonly List<Rect> _boxes = new List<Rect>(16);
        readonly Dictionary<int, Vector2> _prev = new Dictionary<int, Vector2>(16);
        readonly Dictionary<int, Episode> _episodes = new Dictionary<int, Episode>(16);
        int _bodyCount;
        int _insideCount;
        int _crossCount;
        int _warned;

        public UwbWallAudit(VenuePlayerSync sync, UwbSessionTrace trace)
        {
            _sync = sync;
            _space = sync.space;
            _trace = trace;
            CollectObstructBoxes();
            _sync.Presented += OnPresented;
            Debug.Log($"[UwbWallAudit] on bodyRadius={BodyRadiusM}m boxes={_boxes.Count}");
        }

        public void Dispose()
        {
            _sync.Presented -= OnPresented;
            foreach (KeyValuePair<int, Episode> kv in _episodes)
            {
                if (kv.Value.active)
                    Flush(kv.Key, kv.Value);
            }
            _episodes.Clear();
            Debug.Log($"[UwbWallAudit] summary near={_bodyCount} inside={_insideCount} crossed={_crossCount}");
        }

        void OnPresented(int id, Vector3 world)
        {
            Vector3 v = _space.FromWorld(world);
            var xz = new Vector2(v.x, v.z);
            Vector3 probe = ProbeWorld(xz);
            float scale = Mathf.Max(0.0001f, _space.unityUnitsPerMeter);

            float dist = BodyRadiusM;
            string name = null;
            int n = Physics.OverlapSphereNonAlloc(probe, BodyRadiusM * scale, _hits, _mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider c = _hits[i];
                if (c == null || c.name == "Ground")
                    continue;
                Vector3 cp = SupportsClosestPoint(c) ? c.ClosestPoint(probe) : c.bounds.ClosestPoint(probe);
                Vector3 cv = _space.FromWorld(cp);
                float d = Vector2.Distance(xz, new Vector2(cv.x, cv.z));
                if (d < dist)
                {
                    dist = d;
                    name = c.name;
                }
            }

            for (int i = 0; i < _boxes.Count; i++)
            {
                float d = DistanceToRect(xz, _boxes[i]);
                if (d < dist)
                {
                    dist = d;
                    name = ObstructPrefix + "#" + i;
                }
            }

            bool crossed = false;
            string crossName = null;
            if (_prev.TryGetValue(id, out Vector2 prev) && (prev - xz).sqrMagnitude > 1e-8f)
            {
                if (Physics.Linecast(ProbeWorld(prev), probe, out RaycastHit hit, _mask, QueryTriggerInteraction.Ignore) &&
                    hit.collider != null && hit.collider.name != "Ground")
                {
                    crossed = true;
                    crossName = hit.collider.name;
                }
                else
                {
                    for (int i = 0; i < _boxes.Count && !crossed; i++)
                    {
                        if (SegmentEntersRect(prev, xz, _boxes[i]))
                        {
                            crossed = true;
                            crossName = ObstructPrefix + "#" + i;
                        }
                    }
                }
            }
            _prev[id] = xz;

            if (!_episodes.TryGetValue(id, out Episode e))
            {
                e = new Episode();
                _episodes.Add(id, e);
            }

            if (dist >= BodyRadiusM && !crossed)
            {
                if (e.active)
                    Flush(id, e);
                return;
            }

            long now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
            if (!e.active)
            {
                e.active = true;
                e.startMs = now;
                e.frames = 0;
                e.minDist = float.PositiveInfinity;
                e.minName = null;
                e.inside = false;
                e.crossed = false;
                e.crossName = null;
            }

            e.endMs = now;
            e.frames++;
            if (dist < e.minDist)
            {
                e.minDist = dist;
                e.minAt = xz;
                e.minName = name;
            }
            if (dist <= 0.001f)
                e.inside = true;
            if (crossed && !e.crossed)
            {
                e.crossed = true;
                e.crossName = crossName;
                e.crossFrom = prev;
                e.crossTo = xz;
            }
        }

        void Flush(int id, Episode e)
        {
            e.active = false;
            _bodyCount++;
            if (e.inside)
                _insideCount++;
            if (e.crossed)
                _crossCount++;

            var inv = CultureInfo.InvariantCulture;
            string line =
                "{\"kind\":\"wall\",\"id\":" + id +
                ",\"startMs\":" + e.startMs +
                ",\"endMs\":" + e.endMs +
                ",\"frames\":" + e.frames +
                ",\"minDist\":" + e.minDist.ToString("0.###", inv) +
                ",\"at\":[" + e.minAt.x.ToString("0.###", inv) + "," + e.minAt.y.ToString("0.###", inv) + "]" +
                ",\"name\":\"" + (e.minName ?? "") + "\"" +
                ",\"inside\":" + (e.inside ? "true" : "false") +
                ",\"crossed\":" + (e.crossed ? "true" : "false") +
                (e.crossed
                    ? ",\"crossName\":\"" + e.crossName + "\",\"crossFrom\":[" +
                      e.crossFrom.x.ToString("0.###", inv) + "," + e.crossFrom.y.ToString("0.###", inv) + "],\"crossTo\":[" +
                      e.crossTo.x.ToString("0.###", inv) + "," + e.crossTo.y.ToString("0.###", inv) + "]"
                    : "") +
                "}";
            _trace.EnqueueJsonLine(line);

            if ((e.inside || e.crossed) && _warned < MaxConsoleWarnings)
            {
                _warned++;
                Debug.LogWarning(
                    $"[UwbWallAudit] id={id} {(e.crossed ? "crossed" : "inside")} {e.crossName ?? e.minName} " +
                    $"at=({e.minAt.x:0.##},{e.minAt.y:0.##}) frames={e.frames}");
            }
        }

        Vector3 ProbeWorld(Vector2 venueXz)
        {
            return _space.ToWorld(new Vector3(venueXz.x, ProbeHeightM, venueXz.y));
        }

        static bool SupportsClosestPoint(Collider c)
        {
            if (c is BoxCollider || c is SphereCollider || c is CapsuleCollider)
                return true;
            return c is MeshCollider mc && mc.convex;
        }

        static float DistanceToRect(Vector2 p, Rect r)
        {
            float dx = Mathf.Max(r.xMin - p.x, 0f, p.x - r.xMax);
            float dz = Mathf.Max(r.yMin - p.y, 0f, p.y - r.yMax);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        static bool SegmentEntersRect(Vector2 a, Vector2 b, Rect r)
        {
            if (r.Contains(a))
                return false;
            float len = Vector2.Distance(a, b);
            int n = Mathf.Max(1, Mathf.CeilToInt(len / 0.02f));
            for (int i = 1; i <= n; i++)
            {
                if (r.Contains(Vector2.Lerp(a, b, i / (float)n)))
                    return true;
            }
            return false;
        }

        void CollectObstructBoxes()
        {
            GameObject[] roots = UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects();
            for (int r = 0; r < roots.Length; r++)
            {
                Transform[] transforms = roots[r].GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < transforms.Length; i++)
                {
                    Transform t = transforms[i];
                    if (!t.name.StartsWith(ObstructPrefix, StringComparison.Ordinal))
                        continue;
                    if (t.parent != null && t.parent.name.StartsWith(ObstructPrefix, StringComparison.Ordinal))
                        continue;
                    if (t.GetComponentInChildren<Collider>() != null)
                        continue;
                    Renderer[] rends = t.GetComponentsInChildren<Renderer>(true);
                    if (rends == null || rends.Length == 0)
                        continue;
                    Bounds b = rends[0].bounds;
                    for (int k = 1; k < rends.Length; k++)
                        b.Encapsulate(rends[k].bounds);
                    Vector3 a = _space.FromWorld(new Vector3(b.min.x, b.center.y, b.min.z));
                    Vector3 c = _space.FromWorld(new Vector3(b.max.x, b.center.y, b.max.z));
                    _boxes.Add(Rect.MinMaxRect(
                        Mathf.Min(a.x, c.x), Mathf.Min(a.z, c.z), Mathf.Max(a.x, c.x), Mathf.Max(a.z, c.z)));
                }
            }
        }
    }
}
