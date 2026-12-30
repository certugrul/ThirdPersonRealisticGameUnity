using UnityEngine;

namespace LostTemple.Environment
{
    /// <summary>
    /// Subtle post-rain autumn atmosphere: floating pollen/dust motes illuminated by sunbeams
    /// and gentle wind-rippled UV drift on wet puddle materials.
    /// </summary>
    public class EnvironmentAtmosphereFX : MonoBehaviour
    {
        [SerializeField] private Material puddleMaterial;
        [SerializeField] private Vector2 rippleSpeed = new Vector2(0.03f, 0.02f);

        private void Start()
        {
            CreateDustParticles();
        }

        private void Update()
        {
            if (puddleMaterial != null)
            {
                Vector2 offset = new Vector2(Time.time * rippleSpeed.x, Time.time * rippleSpeed.y);
                if (puddleMaterial.HasProperty("_NormalMap"))
                    puddleMaterial.SetTextureOffset("_NormalMap", offset);
            }
        }

        private void CreateDustParticles()
        {
            var go = new GameObject("Atmosphere_PollenDust");
            go.transform.SetParent(transform, false);
            go.transform.position = new Vector3(0f, 3.5f, 0f);

            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.maxParticles = 280;
            main.startLifetime = new ParticleSystem.MinMaxCurve(6f, 12f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.08f, 0.28f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.025f, 0.06f);
            main.startColor = new Color(0.86f, 0.82f, 0.68f, 0.35f);
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.prewarm = true;

            var emission = ps.emission;
            emission.rateOverTime = 26f;

            var shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(70f, 8f, 70f);

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.x = new ParticleSystem.MinMaxCurve(0.18f, 0.45f);
            vel.y = new ParticleSystem.MinMaxCurve(-0.04f, 0.06f);
            vel.z = new ParticleSystem.MinMaxCurve(0.08f, 0.22f);

            var col = ps.colorOverLifetime;
            col.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.55f, 0.25f), new GradientAlphaKey(0.55f, 0.75f), new GradientAlphaKey(0f, 1f) });
            col.color = grad;

            var renderer = go.GetComponent<ParticleSystemRenderer>();
            Shader sh = Shader.Find("HDRP/Unlit") ?? Shader.Find("Sprites/Default");
            if (sh != null)
            {
                var mat = new Material(sh);
                mat.color = new Color(0.9f, 0.86f, 0.72f, 0.32f);
                renderer.sharedMaterial = mat;
            }
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }
    }
}
