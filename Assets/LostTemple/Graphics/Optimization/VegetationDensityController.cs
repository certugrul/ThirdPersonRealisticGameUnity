using System.Collections.Generic;
using UnityEngine;

namespace LostTemple.Graphics
{
    /// <summary>
    /// Deterministic zero-GC vegetation density, distance culling, and LOD bias controller.
    /// Operates cleanly on existing Poly Haven foliage/tree groups without destroying scene objects.
    /// </summary>
    [DisallowMultipleComponent]
    public class VegetationDensityController : MonoBehaviour
    {
        private struct FoliageEntry
        {
            public Renderer[] Renderers;
            public Vector3 Position;
            public float DensityBucket; // deterministic [0..1] hash
            public bool AllowedByDensity;
            public bool CurrentlyVisible;
        }

        private const float HysteresisMeters = 4.0f;
        private const float CameraMoveThresholdSqr = 4.0f; // 2.0m movement before re-culling

        public int TotalFoliageCount => _entries.Count;
        public int ActiveFoliageCount { get; private set; }
        public float CurrentDensity => _density;
        public float CurrentCullDistance => _cullDistance;

        private readonly List<FoliageEntry> _entries = new List<FoliageEntry>(1024);
        private float _density = 1.0f;
        private float _cullDistance = 52f;
        private float _cullTimer;
        private bool _cached;
        private bool _hasCulledOnce;
        private Vector3 _lastCullCamPos;
        private Transform _camTransform;

        private void Awake()
        {
            CacheFoliage();
        }

        private void CacheFoliage()
        {
            if (_cached) return;
            _entries.Clear();

            var folParent = GameObject.Find("Undergrowth") ?? GameObject.Find("Foliage");
            if (folParent != null)
            {
                Transform pt = folParent.transform;
                int count = pt.childCount;
                for (int i = 0; i < count; i++)
                {
                    var child = pt.GetChild(i).gameObject;
                    var renderers = child.GetComponentsInChildren<Renderer>(true);
                    // Deterministic golden-ratio hash distributes density reduction evenly across the whole forest
                    float bucket = (i * 0.61803398875f) % 1f;
                    _entries.Add(new FoliageEntry
                    {
                        Renderers = renderers,
                        Position = child.transform.position,
                        DensityBucket = bucket,
                        AllowedByDensity = true,
                        CurrentlyVisible = true
                    });
                }
            }

            _cached = true;
            ActiveFoliageCount = _entries.Count;
        }

        public void Apply(float density, float cullDistance, float lodBias)
        {
            CacheFoliage();

            _density = Mathf.Clamp(density, 0.25f, 1.0f);
            _cullDistance = Mathf.Clamp(cullDistance, 20f, 120f);
            QualitySettings.lodBias = Mathf.Clamp(lodBias, 0.4f, 1.6f);

            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                e.AllowedByDensity = e.DensityBucket <= _density;
                _entries[i] = e;
            }

            ApplyDistanceCulling(force: true);
        }

        private void Update()
        {
            if (_entries.Count == 0) return;

            _cullTimer += Time.unscaledDeltaTime;
            if (_cullTimer >= 0.25f)
            {
                _cullTimer = 0f;
                ApplyDistanceCulling(force: false);
            }
        }

        private void ApplyDistanceCulling(bool force)
        {
            if (_camTransform == null && Camera.main != null)
                _camTransform = Camera.main.transform;

            bool hasCam = _camTransform != null;
            Vector3 camPos = hasCam ? _camTransform.position : Vector3.zero;

            if (!force && _hasCulledOnce && hasCam)
            {
                float mdx = camPos.x - _lastCullCamPos.x;
                float mdz = camPos.z - _lastCullCamPos.z;
                if ((mdx * mdx + mdz * mdz) < CameraMoveThresholdSqr)
                    return;
            }

            _lastCullCamPos = camPos;
            _hasCulledOnce = true;

            float sqrShow = _cullDistance * _cullDistance;
            float hideDist = _cullDistance + HysteresisMeters;
            float sqrHide = hideDist * hideDist;
            int active = 0;

            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Renderers == null) continue;

                bool shouldBeVisible = e.AllowedByDensity;
                if (shouldBeVisible && hasCam)
                {
                    float dx = e.Position.x - camPos.x;
                    float dz = e.Position.z - camPos.z;
                    float sqrDist = dx * dx + dz * dz;
                    shouldBeVisible = e.CurrentlyVisible ? (sqrDist <= sqrHide) : (sqrDist <= sqrShow);
                }

                if (force || e.CurrentlyVisible != shouldBeVisible)
                {
                    var rends = e.Renderers;
                    for (int r = 0; r < rends.Length; r++)
                    {
                        var rend = rends[r];
                        if (rend != null && rend.enabled != shouldBeVisible)
                            rend.enabled = shouldBeVisible;
                    }
                    e.CurrentlyVisible = shouldBeVisible;
                    _entries[i] = e;
                }

                if (shouldBeVisible) active++;
            }

            ActiveFoliageCount = active;
        }
    }
}
