using System.Collections.Generic;
using UnityEngine;

namespace LostTemple.Environment
{
    /// <summary>
    /// Centralized wind animation driver: updates all registered foliage/tree transforms
    /// within cull distance of Camera.main in a single tight loop (zero per-object Update overhead).
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public class EnvironmentWindManager : MonoBehaviour
    {
        private static EnvironmentWindManager _instance;
        private readonly List<EnvironmentWindMotion> _items = new List<EnvironmentWindMotion>(640);
        [SerializeField] private float maxAnimateDist = 42f;
        private Camera _cachedCam;

        public static float GlobalGustMultiplier { get; set; } = 1.0f;

        public static void Register(EnvironmentWindMotion item)
        {
            if (_instance == null)
            {
                var go = new GameObject("EnvironmentWindManager");
                _instance = go.AddComponent<EnvironmentWindManager>();
                DontDestroyOnLoad(go);
            }
            if (!_instance._items.Contains(item))
                _instance._items.Add(item);
        }

        public static void Unregister(EnvironmentWindMotion item)
        {
            if (_instance != null)
                _instance._items.Remove(item);
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }

        private void Update()
        {
            if (_cachedCam == null) _cachedCam = Camera.main;
            Vector3 camPos = _cachedCam != null ? _cachedCam.transform.position : Vector3.zero;
            float maxDistSq = maxAnimateDist * maxAnimateDist;
            float now = Time.time;

            for (int i = _items.Count - 1; i >= 0; i--)
            {
                var it = _items[i];
                if (it == null)
                {
                    _items.RemoveAt(i);
                    continue;
                }
                if ((it.CachedWorldPos - camPos).sqrMagnitude > maxDistSq) continue;
                it.Tick(now);
            }
        }
    }

    /// <summary>
    /// Registers with EnvironmentWindManager for lightweight distance-culled gentle wind sway.
    /// Zero per-instance MonoBehaviour.Update() overhead.
    /// </summary>
    public class EnvironmentWindMotion : MonoBehaviour
    {
        [SerializeField] private float swayAngleDeg = 1.1f;
        [SerializeField] private float swaySpeed = 0.85f;
        [SerializeField] private Vector3 swayAxis = new Vector3(1f, 0f, 0.35f);

        private Transform _tr;
        private Quaternion _baseRot;
        private float _phase;
        private Vector3 _normAxis;
        public Vector3 CachedWorldPos { get; private set; }

        public void Configure(float angleDeg, float speed)
        {
            swayAngleDeg = angleDeg;
            swaySpeed = speed;
        }

        private void Awake()
        {
            _tr = transform;
            _baseRot = _tr.localRotation;
            _normAxis = swayAxis.normalized;
            CachedWorldPos = _tr.position;
            _phase = CachedWorldPos.x * 0.37f + CachedWorldPos.z * 0.61f;
        }

        private void OnEnable()
        {
            EnvironmentWindManager.Register(this);
        }

        private void OnDisable()
        {
            EnvironmentWindManager.Unregister(this);
        }

        public void Tick(float timeNow)
        {
            float t = timeNow * swaySpeed + _phase;
            float gust = Mathf.Sin(t) * 0.65f + Mathf.Sin(t * 2.13f + 1.4f) * 0.35f;
            float angle = Mathf.Clamp(gust * swayAngleDeg * EnvironmentWindManager.GlobalGustMultiplier, -8f, 8f);
            _tr.localRotation = _baseRot * Quaternion.AngleAxis(angle, _normAxis);
        }
    }
}
