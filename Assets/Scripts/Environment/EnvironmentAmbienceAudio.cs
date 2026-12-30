using UnityEngine;

namespace LostTemple.Environment
{
    /// <summary>
    /// Procedural layered autumn forest ambience: soft looping wind bed and subtle distant bird calls.
    /// Zero external dependencies; clean, low-CPU background soundscape.
    /// </summary>
    public class EnvironmentAmbienceAudio : MonoBehaviour
    {
        [SerializeField] private float windVolume = 0.20f;
        [SerializeField] private float birdVolume = 0.12f;

        private AudioSource _windSource;
        private AudioSource _birdSource;
        private float _nextBirdTime;

        private void Awake()
        {
            _windSource = gameObject.AddComponent<AudioSource>();
            _windSource.loop = true;
            _windSource.spatialBlend = 0f;
            _windSource.volume = windVolume;
            _windSource.clip = CreateWindClip();
            _windSource.Play();

            _birdSource = gameObject.AddComponent<AudioSource>();
            _birdSource.loop = false;
            _birdSource.spatialBlend = 0.35f;
            _birdSource.volume = birdVolume;
            _birdSource.clip = CreateBirdCallClip();
            _nextBirdTime = Random.Range(3f, 8f);
        }

        private void Update()
        {
            _nextBirdTime -= Time.deltaTime;
            if (_nextBirdTime <= 0f)
            {
                _birdSource.pitch = Random.Range(0.88f, 1.18f);
                _birdSource.PlayOneShot(_birdSource.clip, birdVolume * Random.Range(0.6f, 1.0f));
                _nextBirdTime = Random.Range(7f, 16f);
            }
        }

        private static AudioClip CreateWindClip()
        {
            const int sr = 22050;
            int len = sr * 6;
            float[] data = new float[len];
            var rng = new System.Random(101);
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float white = (float)(rng.NextDouble() * 2.0 - 1.0);
                lp += (white - lp) * 0.018f;
                float t = (float)i / len;
                float swell = 0.65f + 0.35f * Mathf.Sin(t * Mathf.PI * 2f);
                data[i] = lp * swell * 1.4f;
            }
            var clip = AudioClip.Create("Ambience_ForestWind", len, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static AudioClip CreateBirdCallClip()
        {
            const int sr = 22050;
            int len = (int)(sr * 0.55f);
            float[] data = new float[len];
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = (float)i / len;
                float env = Mathf.Sin(Mathf.Clamp01(t * 2f) * Mathf.PI) * 0.6f +
                            Mathf.Sin(Mathf.Clamp01((t - 0.45f) * 2f) * Mathf.PI) * 0.5f;
                float freq = Mathf.Lerp(2150f, 3050f, Mathf.Sin(t * Mathf.PI * 3f) * 0.5f + 0.5f);
                phase += (2f * Mathf.PI * freq) / sr;
                data[i] = Mathf.Sin(phase) * Mathf.Clamp01(env) * 0.25f;
            }
            var clip = AudioClip.Create("Ambience_DistantBird", len, 1, sr, false);
            clip.SetData(data, 0);
            return clip;
        }
    }
}
