using UnityEngine;

namespace LostTemple.Player
{
    /// <summary>
    /// Procedural, foot-synced foley audio for grounded human feel (no external audio assets required):
    /// - Left/Right footstep heel thuds triggered strictly by actual animated foot bone ground strikes.
    /// - Gait-scaled volume & pitch (crouch quiet, walk soft, run firm, sprint heavy).
    /// - Weighted landing impact thumps driven by PlayerController.OnLanded.
    /// - Subtle rubber-sole brake scuff when initiating a hard sprint stop.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(AudioSource))]
    public class PlayerFeelAudio : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private Animator animator;
        [SerializeField] private ThirdPersonPlayerController playerController;

        [Header("Volumes")]
        [SerializeField] [Range(0f, 1f)] private float walkStepVolume = 0.24f;
        [SerializeField] [Range(0f, 1f)] private float sprintStepVolume = 0.48f;
        [SerializeField] [Range(0f, 1f)] private float crouchStepVolume = 0.11f;
        [SerializeField] [Range(0f, 1f)] private float landingVolume = 0.55f;
        [SerializeField] [Range(0f, 1f)] private float brakeScuffVolume = 0.28f;

        [Header("Foot Strike Detection")]
        [SerializeField] private float footStrikeHeightThreshold = 0.165f;
        [SerializeField] private float perFootCooldown = 0.22f;

        private AudioSource _audioSource;
        private AudioClip _footstepClip;
        private AudioClip _landingClip;
        private AudioClip _brakeScuffClip;

        private Transform _leftFoot;
        private Transform _rightFoot;
        private bool _leftWasDown = true;
        private bool _rightWasDown = true;
        private float _leftCooldown;
        private float _rightCooldown;
        private bool _wasBraking;
        private int _footstepCount;

        public event System.Action<float, bool> OnFootstep;
        public event System.Action OnHardBrake;

        public AudioClip FootstepClip => _footstepClip;
        public AudioClip LandingClip => _landingClip;
        public AudioClip BrakeScuffClip => _brakeScuffClip;
        public int FootstepCount => _footstepCount;

        public void SetupReferences(Animator targetAnimator, ThirdPersonPlayerController controller)
        {
            animator = targetAnimator;
            playerController = controller;
        }

        private void Awake()
        {
            _audioSource = GetComponent<AudioSource>();
            _audioSource.playOnAwake = false;
            _audioSource.spatialBlend = 0.35f;

            if (animator == null)
                animator = GetComponentInChildren<Animator>();
            if (playerController == null)
                playerController = GetComponent<ThirdPersonPlayerController>();

            _footstepClip = CreateThudClip("Proc_Footstep", 0.085f, 105f, 0.22f);
            _landingClip = CreateThudClip("Proc_Landing", 0.16f, 72f, 0.34f);
            _brakeScuffClip = CreateScuffClip("Proc_BrakeScuff", 0.20f);
        }

        private void Start()
        {
            if (animator != null && animator.isHuman)
            {
                _leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
                _rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            }
        }

        private void OnEnable()
        {
            if (playerController != null)
                playerController.OnLanded += HandleLanded;
        }

        private void OnDisable()
        {
            if (playerController != null)
                playerController.OnLanded -= HandleLanded;
        }

        private void Update()
        {
            if (playerController == null || _audioSource == null) return;
            float dt = Time.deltaTime;
            if (_leftCooldown > 0f) _leftCooldown -= dt;
            if (_rightCooldown > 0f) _rightCooldown -= dt;

            bool braking = playerController.IsBraking;
            if (braking && !_wasBraking && playerController.IsGrounded && _brakeScuffClip != null)
            {
                _audioSource.pitch = Random.Range(0.92f, 1.08f);
                _audioSource.PlayOneShot(_brakeScuffClip, brakeScuffVolume);
                OnHardBrake?.Invoke();
            }
            _wasBraking = braking;

            if (!playerController.IsGrounded || playerController.CurrentSpeed < 0.45f)
            {
                _leftWasDown = true;
                _rightWasDown = true;
                return;
            }

            float rootY = transform.position.y;
            if (_leftFoot != null)
            {
                bool isDown = (_leftFoot.position.y - rootY) <= footStrikeHeightThreshold;
                if (isDown && !_leftWasDown && _leftCooldown <= 0f)
                {
                    PlayFootstep(true);
                    _leftCooldown = perFootCooldown;
                }
                _leftWasDown = isDown;
            }

            if (_rightFoot != null)
            {
                bool isDown = (_rightFoot.position.y - rootY) <= footStrikeHeightThreshold;
                if (isDown && !_rightWasDown && _rightCooldown <= 0f)
                {
                    PlayFootstep(false);
                    _rightCooldown = perFootCooldown;
                }
                _rightWasDown = isDown;
            }
        }

        private void PlayFootstep(bool isLeftFoot)
        {
            if (_footstepClip == null) return;
            float speed = playerController.CurrentSpeed;
            float vol;
            float basePitch;

            if (playerController.IsCrouching)
            {
                vol = crouchStepVolume;
                basePitch = 0.85f;
            }
            else if (speed > 4.5f)
            {
                vol = sprintStepVolume;
                basePitch = 1.08f;
            }
            else
            {
                vol = Mathf.Lerp(walkStepVolume, sprintStepVolume * 0.82f, Mathf.InverseLerp(1.6f, 4.5f, speed));
                basePitch = 0.96f;
            }

            _audioSource.pitch = basePitch * Random.Range(0.92f, 1.08f);
            _audioSource.PlayOneShot(_footstepClip, vol);
            _footstepCount++;
            OnFootstep?.Invoke(Mathf.Clamp01(vol / Mathf.Max(sprintStepVolume, 0.01f)), isLeftFoot);
        }

        private void HandleLanded(float impactSpeed)
        {
            if (_audioSource == null || _landingClip == null) return;
            float weight = Mathf.Clamp01(Mathf.InverseLerp(2.8f, 13f, impactSpeed));
            if (weight < 0.08f) return;

            _audioSource.pitch = Mathf.Lerp(1.05f, 0.82f, weight) * Random.Range(0.95f, 1.05f);
            _audioSource.PlayOneShot(_landingClip, Mathf.Lerp(0.18f, landingVolume, weight));
        }

        private static AudioClip CreateThudClip(string name, float duration, float baseFreq, float gritAmount)
        {
            const int sampleRate = 22050;
            int samples = Mathf.CeilToInt(sampleRate * duration);
            var data = new float[samples];
            float phase = 0f;
            float lp = 0f;
            var rng = new System.Random(name.GetHashCode());

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)samples;
                float env = Mathf.Exp(-t * 14f) * Mathf.Clamp01(i / 45f);
                float freq = Mathf.Lerp(baseFreq * 1.4f, baseFreq * 0.55f, t);
                phase += (2f * Mathf.PI * freq) / sampleRate;
                float body = Mathf.Sin(phase);

                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (noise - lp) * 0.16f;
                float grit = lp * gritAmount * Mathf.Exp(-t * 28f);

                data[i] = Mathf.Clamp((body * 0.85f + grit) * env, -1f, 1f);
            }

            var clip = AudioClip.Create(name, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateScuffClip(string name, float duration)
        {
            const int sampleRate = 22050;
            int samples = Mathf.CeilToInt(sampleRate * duration);
            var data = new float[samples];
            float lp = 0f;
            float hp = 0f;
            var rng = new System.Random(9137);

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)samples;
                float env = Mathf.Sin(t * Mathf.PI) * Mathf.Exp(-t * 4.5f);
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (noise - lp) * 0.25f;
                hp = lp - (hp * 0.92f + lp * 0.08f);
                data[i] = Mathf.Clamp(hp * env * 1.2f, -1f, 1f);
            }

            var clip = AudioClip.Create(name, samples, 1, sampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
