using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LiveStock.Items
{
    internal enum ProjectileModel
    {
        None, CaptureBall, Bow, Sniper, Bomb, CrazyGun
    }

    internal struct ProjectileFlightState : INetworkStruct
    {
        public ProjectileModel Model;
        public Vector3 Position;
        public Quaternion Rotation;
        public float Scale;
    }

    /// <summary>Displays authoritative flight snapshots without any client physics or damage scripts.</summary>
    internal sealed class ProjectileFlightViews : IDisposable
    {
        private readonly ItemUseManager catalog;
        private readonly GameObject root;
        private readonly Dictionary<ProjectileModel, ObjectPool<Transform>> pools = new();
        private readonly Dictionary<int, (ProjectileModel model, Transform view)> active = new();
        private readonly List<int> retired = new();

        internal ProjectileFlightViews(Scene scene, ItemUseManager catalog)
        {
            this.catalog = catalog;
            root = new GameObject("Remote projectiles");
            SceneManager.MoveGameObjectToScene(root, scene);
        }

        internal bool IsInScene(Scene scene) => root != null && root.scene == scene;

        internal void Render(NetworkDictionary<int, ProjectileFlightState> current,
            NetworkDictionaryReadOnly<int, ProjectileFlightState> from, NetworkDictionaryReadOnly<int, ProjectileFlightState> to, float alpha)
        {
            retired.Clear();
            foreach (var pair in active)
                if (!current.ContainsKey(pair.Key)) retired.Add(pair.Key);
            foreach (int id in retired)
            {
                var (model, view) = active[id];
                pools[model].Release(view);
                active.Remove(id);
            }

            foreach (var pair in current)
            {
                var pose = to.TryGet(pair.Key, out var next) ? next : pair.Value;
                bool spawned = false;
                if (!active.TryGetValue(pair.Key, out var entry))
                {
                    var pool = PoolFor(pose.Model);
                    if (pool == null) continue;
                    entry = (pose.Model, pool.Get());
                    active.Add(pair.Key, entry);
                    spawned = true;
                }
                if (!spawned && from.TryGet(pair.Key, out var previous))
                    entry.view.SetPositionAndRotation(Vector3.Lerp(previous.Position, pose.Position, alpha),
                        Quaternion.Slerp(previous.Rotation, pose.Rotation, alpha));
                else entry.view.SetPositionAndRotation(pose.Position, pose.Rotation);
                entry.view.localScale = Vector3.one * pose.Scale;
                if (!entry.view.gameObject.activeSelf) entry.view.gameObject.SetActive(true);
                if (spawned) ProjectileFx.Restart(entry.view);
            }
        }

        /// <summary>Fallback without snapshot interpolation: shows the latest replicated poses as they are.</summary>
        internal void RenderLatest(NetworkDictionary<int, ProjectileFlightState> current)
        {
            retired.Clear();
            foreach (var pair in active)
                if (!current.ContainsKey(pair.Key)) retired.Add(pair.Key);
            foreach (int id in retired)
            {
                var (model, view) = active[id];
                pools[model].Release(view);
                active.Remove(id);
            }
            foreach (var pair in current)
            {
                var pose = pair.Value;
                bool spawned = false;
                if (!active.TryGetValue(pair.Key, out var entry))
                {
                    var pool = PoolFor(pose.Model);
                    if (pool == null) continue;
                    entry = (pose.Model, pool.Get());
                    active.Add(pair.Key, entry);
                    spawned = true;
                }
                entry.view.SetPositionAndRotation(pose.Position, pose.Rotation);
                entry.view.localScale = Vector3.one * pose.Scale;
                if (!entry.view.gameObject.activeSelf) entry.view.gameObject.SetActive(true);
                if (spawned) ProjectileFx.Restart(entry.view);
            }
        }

        private ObjectPool<Transform> PoolFor(ProjectileModel model)
        {
            if (pools.TryGetValue(model, out var pool)) return pool;
            var prefab = catalog != null ? catalog.VisualPrefab(model) : null;
            if (prefab == null) return null;
            pool = new ObjectPool<Transform>(() =>
                {
                    var view = CreateModel(prefab.transform, root.transform);
                    ProjectileFx.Attach(view, model);
                    return view;
                },
                actionOnRelease: view => view.gameObject.SetActive(false),
                actionOnDestroy: view => Object.Destroy(view.gameObject), collectionCheck: false);
            pools.Add(model, pool);
            return pool;
        }

        internal static Transform CreateModel(Transform source, Transform parent)
        {
            var model = new GameObject(source.name + " (VR visual)");
            model.SetActive(false);
            model.transform.SetParent(parent, false);
            CopyMeshes(source, model);
            return model.transform;
        }

        private static void CopyMeshes(Transform source, GameObject destination)
        {
            destination.layer = source.gameObject.layer;
            if (source.TryGetComponent<MeshFilter>(out var mesh) && source.TryGetComponent<MeshRenderer>(out var renderer))
            {
                destination.AddComponent<MeshFilter>().sharedMesh = mesh.sharedMesh;
                var viewRenderer = destination.AddComponent<MeshRenderer>();
                viewRenderer.sharedMaterials = renderer.sharedMaterials;
                viewRenderer.enabled = renderer.enabled;
                viewRenderer.shadowCastingMode = renderer.shadowCastingMode;
                viewRenderer.receiveShadows = renderer.receiveShadows;
            }
            foreach (Transform child in source)
            {
                if (!child.gameObject.activeSelf) continue;
                var node = new GameObject(child.name);
                node.transform.SetParent(destination.transform, false);
                node.transform.SetLocalPositionAndRotation(child.localPosition, child.localRotation);
                node.transform.localScale = child.localScale;
                CopyMeshes(child, node);
            }
        }

        public void Dispose()
        {
            if (root != null) Object.Destroy(root);
            pools.Clear();
            active.Clear();
            retired.Clear();
        }
    }
}
