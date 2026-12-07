using System;
using System.Collections.Generic;
using LiveStock.Multiplayer;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LiveStock.Items
{
    internal sealed class BombBlast
    {
        private Collider[] overlaps = new Collider[16];
        private readonly HashSet<Component> targets = new();
        private static Material particleMaterial;
        private const int BlastOccluders = ~(1 << 4); // Unity's built-in Water layer holds player-only river banks.

        internal HashSet<Component> CollectTargets(PhysicsScene physics, Vector3 center, float radius)
        {
            targets.Clear();
            int count;
            while ((count = physics.OverlapSphere(center, radius, overlaps, ~0, QueryTriggerInteraction.Ignore)) == overlaps.Length)
                Array.Resize(ref overlaps, overlaps.Length * 2);
            for (int i = 0; i < count; i++)
            {
                var collider = overlaps[i];
                var target = DamageTarget(collider);
                if (target == null || targets.Contains(target)) continue;
                var direction = collider.ClosestPoint(center) - center;
                var distance = direction.magnitude;
                if (distance <= 0.001f ||
                    !physics.Raycast(center, direction / distance, out var hit, distance + 0.01f, BlastOccluders, QueryTriggerInteraction.Ignore) ||
                    DamageTarget(hit.collider) == target)
                    targets.Add(target);
            }
            Array.Clear(overlaps, 0, count);
            return targets;
        }

        private static Component DamageTarget(Collider collider) =>
            (Component)collider.GetComponentInParent<NetworkNpcAuthorityGate>() ?? collider.GetComponentInParent<VRNetworkAvatar>();

        internal static void Play(Scene scene, Vector3 center, float radius)
        {
            var effect = new GameObject("Bomb explosion");
            effect.SetActive(false);
            SceneManager.MoveGameObjectToScene(effect, scene);
            effect.transform.position = center;
            var particles = effect.AddComponent<ParticleSystem>();
            var main = particles.main;
            main.playOnAwake = false;
            main.loop = false;
            main.duration = 0.7f;
            main.stopAction = ParticleSystemStopAction.Destroy;
            main.gravityModifier = 0.2f;
            main.maxParticles = 112;
            var emission = particles.emission;
            emission.enabled = false;
            var shape = particles.shape;
            shape.enabled = false;
            if (particleMaterial == null) particleMaterial = Resources.Load<Material>("BombBlastParticles");
            particles.GetComponent<ParticleSystemRenderer>().sharedMaterial = particleMaterial;
            effect.SetActive(true);
            particles.Play();

            // The amber boundary shows the same world-space radius as the damage query.
            int points = Mathf.Clamp(Mathf.CeilToInt(radius * 18f), 32, 64);
            var particle = new ParticleSystem.EmitParams { startColor = new Color32(255, 181, 44, 255), startLifetime = 0.55f,
                startSize = 0.21f, velocity = Vector3.up * 0.75f };
            for (int i = 0; i < points; i++)
            {
                float angle = 2f * Mathf.PI * i / points;
                particle.position = new Vector3(Mathf.Cos(angle) * radius, 0.08f, Mathf.Sin(angle) * radius);
                particles.Emit(particle, 1);
            }
            particle.position = Vector3.zero;
            particle.startColor = new Color32(255, 91, 23, 255);
            for (int i = 0; i < 42; i++)
            {
                var direction = UnityEngine.Random.onUnitSphere;
                direction.y = Mathf.Abs(direction.y);
                particle.velocity = direction * UnityEngine.Random.Range(radius, 1.5f * radius);
                particle.startSize = UnityEngine.Random.Range(0.15f, 0.38f);
                particle.startLifetime = UnityEngine.Random.Range(0.25f, 0.6f);
                particles.Emit(particle, 1);
            }
        }
    }
}
