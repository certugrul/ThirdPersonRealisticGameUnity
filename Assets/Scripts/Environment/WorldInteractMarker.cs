using UnityEngine;

namespace LostTemple.Environment
{
    /// <summary>
    /// Reusable The Last of Us Part II–style world-space proximity interaction marker:
    /// - Fades in a crisp small white circle (with subtle dark halo) as the player approaches (AwarenessRadius).
    /// - Smoothly expands into a dark-ringed circular key prompt (KeyText) with a compact label inside InteractRadius.
    /// Zero per-frame texture allocations; reusable on any interactable prop.
    /// </summary>
    public class WorldInteractMarker : MonoBehaviour
    {
        [Header("Anchor & Distances")]
        public Vector3 WorldAnchor;
        public float AwarenessRadius = 11.5f;
        public float InteractRadius = 3.2f;
        public bool UseCustomAnchor = false;

        [Header("Prompt Display")]
        public string PromptLabel = "Etkileşim";
        public string KeyText = "E / △";
        public bool IsHidden = false;

        public float CurrentBlend => _dotAlpha + _expandT;
        public bool IsVisibleOnScreen => _isVisibleOnScreen;
        public Vector2 ScreenPos => _screenPos;

        private Transform _playerTransform;
        private Camera _cachedCam;
        private float _dotAlpha;
        private float _smoothProx;
        private float _expandT;
        private bool _isVisibleOnScreen;
        private Vector2 _screenPos;

        private Texture2D _dotTex;
        private Texture2D _circleBgTex;
        private Texture2D _pillBgTex;
        private GUIStyle _keyStyle;
        private GUIStyle _labelStyle;

        private void Awake()
        {
            if (!UseCustomAnchor)
                WorldAnchor = transform.position + Vector3.up * 1.1f;

            CreateTextures();
        }

        private void OnDestroy()
        {
            if (_dotTex != null) Destroy(_dotTex);
            if (_circleBgTex != null) Destroy(_circleBgTex);
            if (_pillBgTex != null) Destroy(_pillBgTex);
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0f) return;

            if (_playerTransform == null)
            {
                var p = GameObject.Find("Player");
                if (p == null)
                {
                    var cc = FindFirstObjectByType<CharacterController>();
                    if (cc != null) p = cc.gameObject;
                }
                _playerTransform = p != null ? p.transform : null;
            }

            Vector3 anchor = UseCustomAnchor ? WorldAnchor : transform.position + Vector3.up * 1.1f;
            float dist = 999f;
            if (_playerTransform != null)
            {
                Vector3 a = _playerTransform.position;
                Vector3 b = anchor;
                a.y = 0f;
                b.y = 0f;
                dist = Vector3.Distance(a, b);
            }

            float targetDotAlpha = 0f;
            float targetProx = 0f;
            if (!IsHidden && dist < AwarenessRadius)
            {
                // Fade in crisply right as the player enters AwarenessRadius so the small hollow circle is visible right away
                float fadeT = Mathf.InverseLerp(AwarenessRadius, AwarenessRadius - 2.5f, dist);
                targetDotAlpha = Mathf.SmoothStep(0f, 0.94f, fadeT);
                targetProx = Mathf.InverseLerp(AwarenessRadius, InteractRadius, dist);
            }

            float targetExpand = (!IsHidden && dist <= InteractRadius) ? 1f : 0f;

            _dotAlpha = Mathf.MoveTowards(_dotAlpha, targetDotAlpha, dt * 4.5f);
            _smoothProx = Mathf.MoveTowards(_smoothProx, targetProx, dt * 3.5f);
            _expandT = Mathf.MoveTowards(_expandT, targetExpand, dt * 6.2f);
        }

        private void OnGUI()
        {
            _isVisibleOnScreen = false;
            if (IsHidden || _dotAlpha <= 0.01f) return;

            if (_cachedCam == null) _cachedCam = Camera.main;
            if (_cachedCam == null) return;

            Vector3 anchor = UseCustomAnchor ? WorldAnchor : transform.position + Vector3.up * 1.1f;
            Vector3 sp = _cachedCam.WorldToScreenPoint(anchor);
            if (sp.z <= 0.1f) return;

            float gx = sp.x;
            float gy = Screen.height - sp.y;
            if (gx < -40f || gx > Screen.width + 40f || gy < -40f || gy > Screen.height + 40f) return;

            _isVisibleOnScreen = true;
            _screenPos = new Vector2(gx, gy);

            EnsureStyles();

            // Subtle breathing pulse when showing the distant hollow circle; grows continuously as player approaches
            float breathe = Mathf.Sin(Time.time * 3.1f) * 1.0f;
            float hollowSz = Mathf.Lerp(10f, 28f, Smooth01(_smoothProx)) + breathe * (1f - _expandT);
            float diameter = Mathf.Lerp(hollowSz, 46f, Smooth01(_expandT));
            Rect r = new Rect(gx - diameter * 0.5f, gy - diameter * 0.5f, diameter, diameter);

            Color oldColor = GUI.color;

            if (_expandT < 0.05f)
            {
                GUI.color = new Color(1f, 1f, 1f, _dotAlpha);
                GUI.DrawTexture(r, _dotTex);
            }
            else
            {
                float smoothE = Smooth01(_expandT);

                // Crossfade solid white dot out as ringed circular prompt expands in
                float dotFade = (1f - smoothE) * _dotAlpha;
                if (dotFade > 0.02f)
                {
                    GUI.color = new Color(1f, 1f, 1f, dotFade);
                    GUI.DrawTexture(r, _dotTex);
                }

                GUI.color = new Color(1f, 1f, 1f, smoothE * 0.98f);
                GUI.DrawTexture(r, _circleBgTex);

                if (smoothE > 0.35f)
                {
                    float textAlpha = Mathf.InverseLerp(0.35f, 0.9f, smoothE);
                    GUI.color = new Color(1f, 1f, 1f, textAlpha);
                    GUI.Label(r, KeyText, _keyStyle);

                    if (!string.IsNullOrEmpty(PromptLabel))
                    {
                        float lblW = Mathf.Max(130f, PromptLabel.Length * 8.6f + 22f);
                        float lblH = 28f;
                        Rect lr = new Rect(gx + diameter * 0.5f + 8f, gy - lblH * 0.5f, lblW, lblH);
                        GUI.Box(lr, PromptLabel, _labelStyle);
                    }
                }
            }

            GUI.color = oldColor;
        }

        private void EnsureStyles()
        {
            if (_keyStyle != null) return;
            _keyStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.95f, 0.97f, 0.98f, 1f) }
            };
            _labelStyle = new GUIStyle(GUI.skin.box)
            {
                normal = { background = _pillBgTex, textColor = new Color(0.93f, 0.96f, 0.97f, 1f) },
                alignment = TextAnchor.MiddleCenter,
                fontSize = 12,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(8, 8, 2, 2)
            };
        }

        private void CreateTextures()
        {
            const int sz = 64;

            // 1. Crisp hollow white ring with subtle dark outer/inner shadow halo (completely transparent interior)
            const int rsz = 128;
            _dotTex = new Texture2D(rsz, rsz, TextureFormat.RGBA32, false);
            _dotTex.wrapMode = TextureWrapMode.Clamp;
            var dp = new Color[rsz * rsz];
            for (int y = 0; y < rsz; y++)
            {
                float ny = (y / (float)(rsz - 1)) * 2f - 1f;
                for (int x = 0; x < rsz; x++)
                {
                    float nx = (x / (float)(rsz - 1)) * 2f - 1f;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    float whiteRing = SmoothRange(0.54f, 0.62f, d) * (1f - SmoothRange(0.76f, 0.84f, d));
                    float darkHalo = SmoothRange(0.42f, 0.56f, d) * (1f - SmoothRange(0.82f, 0.96f, d)) * 0.52f;
                    float a = Mathf.Clamp01(Mathf.Max(whiteRing, darkHalo));
                    Color col = Color.Lerp(new Color(0.03f, 0.05f, 0.07f, 1f), new Color(0.97f, 0.98f, 0.99f, 1f), whiteRing);
                    dp[y * rsz + x] = new Color(col.r, col.g, col.b, a);
                }
            }
            _dotTex.SetPixels(dp);
            _dotTex.Apply();

            // 2. Dark translucent circular disc with crisp white ring rim
            _circleBgTex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            _circleBgTex.wrapMode = TextureWrapMode.Clamp;
            var cp = new Color[sz * sz];
            for (int y = 0; y < sz; y++)
            {
                float ny = (y / (float)(sz - 1)) * 2f - 1f;
                for (int x = 0; x < sz; x++)
                {
                    float nx = (x / (float)(sz - 1)) * 2f - 1f;
                    float d = Mathf.Sqrt(nx * nx + ny * ny);
                    float disc = 1f - SmoothRange(0.84f, 0.92f, d);
                    float rim = SmoothRange(0.75f, 0.81f, d) * (1f - SmoothRange(0.86f, 0.92f, d));
                    float a = Mathf.Clamp01(Mathf.Max(disc * 0.82f, rim * 0.95f));
                    Color col = Color.Lerp(new Color(0.06f, 0.08f, 0.10f, 1f), new Color(0.95f, 0.97f, 0.98f, 1f), rim);
                    cp[y * sz + x] = new Color(col.r, col.g, col.b, a);
                }
            }
            _circleBgTex.SetPixels(cp);
            _circleBgTex.Apply();

            _pillBgTex = new Texture2D(1, 1);
            _pillBgTex.SetPixel(0, 0, new Color(0.06f, 0.08f, 0.10f, 0.78f));
            _pillBgTex.Apply();
        }

        private static float Smooth01(float t)
        {
            t = Mathf.Clamp01(t);
            return t * t * (3f - 2f * t);
        }

        private static float SmoothRange(float edge0, float edge1, float x)
        {
            return Smooth01((x - edge0) / Mathf.Max(edge1 - edge0, 1e-4f));
        }
    }
}
