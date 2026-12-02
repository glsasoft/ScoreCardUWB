using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 在场景里画「纠偏前」原始定位点（小柱 + 环），方便对照穿墙修正后的玩家模型。
    /// </summary>
    public sealed class UwbRawPositionMarkers
    {
        const float LiftY = 0.05f;
        const float StaleSec = 30f;

        readonly VenueSpace _space;
        readonly Transform _root;
        readonly Dictionary<int, Marker> _markers = new Dictionary<int, Marker>(32);
        readonly List<int> _remove = new List<int>(8);
        readonly Color _color = new Color(1f, 0.85f, 0.1f, 0.95f);

        bool _enabled = true;
        Material _sharedMat;

        struct Marker
        {
            public Transform root;
            public float lastUpdate;
        }

        public UwbRawPositionMarkers(VenueSpace space)
        {
            _space = space;
            var go = new GameObject("UwbRawPositionMarkers");
            if (space != null)
                go.transform.SetParent(space.transform, false);
            _root = go.transform;
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                if (_root != null)
                    _root.gameObject.SetActive(value);
            }
        }

        public void UpdateMarker(int playerId, string displayName, Vector3 venueMeters)
        {
            if (!_enabled || _space == null || _root == null)
                return;

            if (!_markers.TryGetValue(playerId, out Marker marker) || marker.root == null)
            {
                marker = new Marker
                {
                    root = CreateMarkerObject(playerId, displayName).transform,
                    lastUpdate = Time.time
                };
                _markers[playerId] = marker;
            }

            Vector3 world = _space.ToWorld(venueMeters);
            world.y += LiftY;
            marker.root.position = world;
            marker.lastUpdate = Time.time;
            _markers[playerId] = marker;
        }

        public void TranslateWorld(Vector3 worldDelta)
        {
            if (worldDelta.sqrMagnitude < 1e-12f)
                return;
            foreach (var kv in _markers)
            {
                if (kv.Value.root != null)
                    kv.Value.root.position += worldDelta;
            }
        }

        public void Tick()
        {
            if (_markers.Count == 0)
                return;
            float now = Time.time;
            _remove.Clear();
            foreach (var kv in _markers)
            {
                if (now - kv.Value.lastUpdate > StaleSec)
                    _remove.Add(kv.Key);
            }

            for (int i = 0; i < _remove.Count; i++)
            {
                int id = _remove[i];
                if (_markers.TryGetValue(id, out Marker m) && m.root != null)
                    Object.Destroy(m.root.gameObject);
                _markers.Remove(id);
            }
        }

        public void Dispose()
        {
            _markers.Clear();
            if (_root != null)
                Object.Destroy(_root.gameObject);
            if (_sharedMat != null)
                Object.Destroy(_sharedMat);
            _sharedMat = null;
        }

        GameObject CreateMarkerObject(int playerId, string displayName)
        {
            var root = new GameObject("Raw_" + playerId + "_" + (displayName ?? ""));
            root.transform.SetParent(_root, false);

            var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pole.name = "Pole";
            pole.transform.SetParent(root.transform, false);
            pole.transform.localPosition = new Vector3(0f, 0.45f, 0f);
            pole.transform.localScale = new Vector3(0.12f, 0.45f, 0.12f);
            Object.Destroy(pole.GetComponent<Collider>());
            ApplyColor(pole);

            var disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            disc.name = "Disc";
            disc.transform.SetParent(root.transform, false);
            disc.transform.localPosition = new Vector3(0f, 0.02f, 0f);
            disc.transform.localScale = new Vector3(0.55f, 0.02f, 0.55f);
            Object.Destroy(disc.GetComponent<Collider>());
            ApplyColor(disc);

            return root;
        }

        void ApplyColor(GameObject go)
        {
            var rend = go.GetComponent<Renderer>();
            if (rend == null)
                return;
            if (_sharedMat == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
                if (shader == null)
                    shader = Shader.Find("Unlit/Color");
                if (shader == null)
                    shader = Shader.Find("Sprites/Default");
                _sharedMat = new Material(shader);
                if (_sharedMat.HasProperty("_BaseColor"))
                    _sharedMat.SetColor("_BaseColor", _color);
                if (_sharedMat.HasProperty("_Color"))
                    _sharedMat.SetColor("_Color", _color);
            }

            rend.sharedMaterial = _sharedMat;
        }
    }
}
