using UnityEngine;

namespace LiveStock.Items
{
    /// <summary>
    /// Glow, trail and spark particles for flying projectiles so they are easy to spot in VR. Purely visual:
    /// added to the Server's real projectiles (CCTV / PC view) and to the clients' flight copies alike.
    /// </summary>
    internal static class ProjectileFx
    {
        private const string FxRootName = "Projectile FX";
        private static Material material;

        private readonly struct Style
        {
            internal readonly Color Color;
            internal readonly float TrailWidth, TrailTime, GlowSize, SparkSize;

            internal Style(Color color, float trailWidth, float trailTime, float glowSize, float sparkSize)
            {
                Color = color; TrailWidth = trailWidth; TrailTime = trailTime; GlowSize = glowSize; SparkSize = sparkSize;
            }
        }

        private static Style StyleFor(ProjectileModel model) => model switch
        {
            ProjectileModel.CaptureBall => new Style(new Color(1f, 0.35f, 0.3f), 0.16f, 0.35f, 0.5f, 0.08f),
            ProjectileModel.Bow => new Style(new Color(1f, 0.9f, 0.35f), 0.10f, 0.40f, 0.35f, 0.06f),
            ProjectileModel.Sniper => new Style(new Color(0.35f, 0.95f, 1f), 0.10f, 0.45f, 0.4f, 0.06f),
            ProjectileModel.Bomb => new Style(new Color(1f, 0.55f, 0.15f), 0.18f, 0.35f, 0.6f, 0.10f),
            ProjectileModel.CrazyGun => new Style(new Color(1f, 0.35f, 0.95f), 0.10f, 0.30f, 0.35f, 0.06f),
            _ => new Style(Color.white, 0.12f, 0.35f, 0.4f, 0.07f)
        };

        private static Material Material
        {
            get
            {
                if (material == null) material = Resources.Load<Material>("ProjectileFx");
                return material;
            }
        }

        /// <summary>Adds the effect once under <paramref name="projectile"/>. Effect sizes stay in world metres.</summary>
        internal static void Attach(Transform projectile, ProjectileModel model)
        {
            if (projectile == null || model == ProjectileModel.None || projectile.Find(FxRootName) != null) return;
            var style = StyleFor(model);
            var root = new GameObject(FxRootName);
            root.layer = projectile.gameObject.layer;
            root.transform.SetParent(projectile, false);

            var trail = root.AddComponent<TrailRenderer>();
            trail.sharedMaterial = Material;
            trail.time = style.TrailTime;
            trail.minVertexDistance = 0.05f;
            trail.widthCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0f));
            trail.widthMultiplier = style.TrailWidth;
            trail.colorGradient = Fade(style.Color);
            trail.textureMode = LineTextureMode.Stretch;
            trail.alignment = LineAlignment.View;
            trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            trail.receiveShadows = false;
            trail.emitting = true;

            AddParticles(root.transform, "Glow", style.Color, style.GlowSize, simulateInWorld: false,
                rateOverTime: 40f, rateOverDistance: 0f, lifetime: 0.08f, speed: 0f);
            AddParticles(root.transform, "Sparks", style.Color, style.SparkSize, simulateInWorld: true,
                rateOverTime: 0f, rateOverDistance: 10f, lifetime: 0.35f, speed: 0.4f);
        }

        /// <summary>Restarts the trail and particles after a pooled projectile moved to its new start point.</summary>
        internal static void Restart(Transform projectile)
        {
            var root = projectile != null ? projectile.Find(FxRootName) : null;
            if (root == null) return;
            if (root.TryGetComponent<TrailRenderer>(out var trail)) trail.Clear();
            foreach (var particles in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                particles.Clear(true);
                particles.Play(true);
            }
        }

        private static void AddParticles(Transform parent, string name, Color color, float size, bool simulateInWorld,
            float rateOverTime, float rateOverDistance, float lifetime, float speed)
        {
            var go = new GameObject(name);
            go.layer = parent.gameObject.layer;
            go.SetActive(false);
            go.transform.SetParent(parent, false);
            var particles = go.AddComponent<ParticleSystem>();
            var main = particles.main;
            main.playOnAwake = true;
            main.loop = true;
            main.duration = 1f;
            main.startLifetime = lifetime;
            main.startSpeed = speed;
            main.startSize = new ParticleSystem.MinMaxCurve(size * 0.7f, size);
            main.startColor = color;
            main.simulationSpace = simulateInWorld ? ParticleSystemSimulationSpace.World : ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Shape; // particle sizes stay in metres on scaled projectiles
            main.maxParticles = 64;
            var emission = particles.emission;
            emission.rateOverTime = rateOverTime;
            emission.rateOverDistance = rateOverDistance;
            var shape = particles.shape;
            shape.enabled = speed > 0f;
            shape.shapeType = ParticleSystemShapeType.Sphere;
            shape.radius = 0.02f;
            var colorOverLifetime = particles.colorOverLifetime;
            colorOverLifetime.enabled = true;
            colorOverLifetime.color = Fade(color);
            var sizeOverLifetime = particles.sizeOverLifetime;
            sizeOverLifetime.enabled = true;
            sizeOverLifetime.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f, 0.3f)));
            var renderer = go.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = Material;
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            go.SetActive(true);
        }

        private static Gradient Fade(Color color)
        {
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.Lerp(color, Color.white, 0.5f), 0f), new GradientColorKey(color, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
            return gradient;
        }
    }
}
