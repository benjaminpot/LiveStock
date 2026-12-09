using System;
using LiveStock.Economy;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LiveStock.Items.Tests
{
    public sealed class ItemProjectilePhysicsTests
    {
        // An asmdef cannot reference predefined Assembly-CSharp. Exercise its public
        // manager API by runtime type; observe real Rigidbody motion, not source text.
        private static readonly Type ManagerType = Type.GetType("LiveStock.Items.ItemUseManager, Assembly-CSharp", true);
        private static readonly Type ProjectileType = Type.GetType("LiveStock.Items.ItemProjectile, Assembly-CSharp", true);
        private static readonly string[] ItemIds = { "capture-ball", "bow", "sniper", "bomb" };

        private static GameObject Child(GameObject parent, string name)
        {
            var child = new GameObject(name);
            child.SetActive(false);
            child.transform.SetParent(parent.transform, false);
            return child;
        }

        private static void Initialize(MonoBehaviour behaviour)
        {
            // Preview scenes do not dispatch non-ExecuteAlways lifecycle methods.
            // SendMessage would hit Unity's play-mode assertion in this context.
            behaviour.GetType().GetMethod("Awake",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(behaviour, null);
        }

        private static void Reference(Object target, string property, Object value)
        {
            var serialized = new SerializedObject(target);
            serialized.FindProperty(property).objectReferenceValue = value;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        [TestCase("CaptureBall")]
        [TestCase("BowProjectile")]
        [TestCase("SniperProjectile")]
        [TestCase("BombProjectile")]
        [TestCase("CrazyGunProjectile")]
        public void VrModelSharesTheAuthoredMeshesWithoutAnyHitComponents(string projectileName)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/_Project/Prefabs/Items/{projectileName}.prefab");
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = new GameObject("Client visual fixture");
                SceneManager.MoveGameObjectToScene(root, scene);
                var views = Type.GetType("LiveStock.Items.ProjectileFlightViews, Assembly-CSharp", true);
                var visual = (Transform)views.GetMethod("CreateModel",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(null, new object[] { prefab.transform, root.transform });
                visual.gameObject.SetActive(true);
                var authored = prefab.GetComponentsInChildren<MeshFilter>();
                var rendered = visual.GetComponentsInChildren<MeshFilter>();
                Assert.That(rendered.Length, Is.EqualTo(authored.Length).And.GreaterThan(0));
                for (int i = 0; i < authored.Length; i++)
                {
                    Assert.That(rendered[i].sharedMesh, Is.SameAs(authored[i].sharedMesh));
                    Assert.That(rendered[i].GetComponent<MeshRenderer>().sharedMaterials,
                        Is.EqualTo(authored[i].GetComponent<MeshRenderer>().sharedMaterials));
                }
                Assert.That(visual.GetComponentsInChildren<Collider>(true), Is.Empty);
                Assert.That(visual.GetComponentsInChildren<Rigidbody>(true), Is.Empty);
                Assert.That(visual.GetComponentsInChildren(ProjectileType, true), Is.Empty);
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void MainGameRiverCollidersStopTheVrCapsuleButLeaveTheBridgeOpen()
        {
            var scene = EditorSceneManager.OpenPreviewScene("Assets/_Project/Scenes/_flow test/MainGame.unity");
            try
            {
                var physics = scene.GetPhysicsScene();
                int water = LayerMask.GetMask("Water");
                bool Cast(Vector3 feet, Vector3 direction, float distance) =>
                    physics.CapsuleCast(feet + Vector3.up * 0.25f, feet + Vector3.up * 1.15f, 0.25f,
                        direction, out _, distance, water, QueryTriggerInteraction.Ignore);

                Assert.That(Cast(new Vector3(2.5f, 1.55f, 6.4f), Vector3.forward, 1.5f), Is.True,
                    "A sheep leaving the central island must hit the bank.");
                Assert.That(Cast(new Vector3(2.5f, 1.85f, 11.6f), Vector3.back, 1.5f), Is.True,
                    "A jumping sheep must still hit the opposite bank.");
                Assert.That(Cast(new Vector3(0f, 1.75f, 6.4f), Vector3.forward, 5.2f), Is.False,
                    "A sheep must be able to cross Bridge Hub South.");

                var ball = new GameObject("Test projectile");
                SceneManager.MoveGameObjectToScene(ball, scene);
                ball.transform.position = new Vector3(2.5f, 2.15f, 6.4f);
                ball.AddComponent<SphereCollider>().radius = 0.07f;
                var body = ball.AddComponent<Rigidbody>();
                body.useGravity = false;
                body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                body.linearVelocity = Vector3.forward * 10f;
                physics.Simulate(0.1f);
                Assert.That(body.position.z, Is.GreaterThan(7.2f), "The invisible bank must not stop projectiles.");

                var source = new GameObject("Test spotlight");
                SceneManager.MoveGameObjectToScene(source, scene);
                source.transform.position = new Vector3(2.5f, 2.15f, 6.4f);
                var light = source.AddComponent<Light>();
                light.type = LightType.Spot;
                light.range = 4f;
                var checkLight = Type.GetType("CCTVViewSwitcher, Assembly-CSharp", true).GetMethod("HitsSpotlight",
                    System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                Assert.That(checkLight.Invoke(null, new object[] { physics, light,
                    new Vector3(2.5f, 2.15f, 7.8f), ball.transform, Physics.AllLayers }), Is.True,
                    "The river boundary must not occlude CCTV light.");
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void BombTargetsAreInRangeUnobstructedAndDeduplicated()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var npcType = Type.GetType("LiveStock.Multiplayer.NetworkNpcAuthorityGate, Assembly-CSharp", true);
                Component Target(string name, Vector3 position)
                {
                    var root = new GameObject(name);
                    SceneManager.MoveGameObjectToScene(root, scene);
                    root.transform.position = position;
                    root.AddComponent<BoxCollider>().size = Vector3.one * 0.3f;
                    return root.AddComponent(npcType);
                }

                var near = Target("within reach", Vector3.right * 2);
                var second = Target("another within reach", Vector3.forward * 2);
                var extraCollider = new GameObject("another collider");
                SceneManager.MoveGameObjectToScene(extraCollider, scene);
                extraCollider.transform.SetParent(near.transform, false);
                extraCollider.transform.localPosition = Vector3.up * 0.25f;
                extraCollider.AddComponent<SphereCollider>().radius = 0.15f;
                Target("outside", Vector3.right * 3.5f);
                Target("behind wall", Vector3.left * 2);
                var wall = new GameObject("wall");
                SceneManager.MoveGameObjectToScene(wall, scene);
                wall.transform.position = Vector3.left;
                wall.AddComponent<BoxCollider>().size = new Vector3(0.2f, 3f, 3f);
                var boundary = new GameObject("player-only river boundary");
                SceneManager.MoveGameObjectToScene(boundary, scene);
                boundary.layer = LayerMask.NameToLayer("Water");
                boundary.transform.position = Vector3.right;
                boundary.AddComponent<BoxCollider>().size = new Vector3(0.2f, 3f, 3f);
                Physics.SyncTransforms();

                var blastType = Type.GetType("LiveStock.Items.BombBlast, Assembly-CSharp", true);
                var blast = Activator.CreateInstance(blastType, true);
                var targets = blastType.GetMethod("CollectTargets",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(blast, new object[] { scene.GetPhysicsScene(), Vector3.zero, 3f });
                Assert.That(targets, Is.EquivalentTo(new[] { near, second }));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void WarmedProjectileMovesAndReusedProjectileGetsItsNewVelocity()
        {
            var scene = EditorSceneManager.NewPreviewScene();
            var physics = scene.GetPhysicsScene();
            Assert.That(physics.IsValid(), Is.True);
            Assert.That(physics, Is.Not.EqualTo(Physics.defaultPhysicsScene), "Never simulate the user's scene.");
            var root = new GameObject("Isolated item physics fixture");
            SceneManager.MoveGameObjectToScene(root, scene);
            MonoBehaviour manager = null;
            try
            {
                var moneyObject = Child(root, "Wallet");
                var money = moneyObject.AddComponent<MoneyManager>();
                moneyObject.SetActive(true);
                // Non-ExecuteAlways components do not receive Awake in EditMode.
                Initialize(money);
                Assert.That(money.RegisterPlayer("A"), Is.True);
                Assert.That(money.RegisterPlayer("B"), Is.True);
                money.AddMoney("A", 10000);
                money.AddMoney("B", 10000);

                var shopObject = Child(root, "Inventory");
                var shop = shopObject.AddComponent<ShopManager>();
                Reference(shop, "moneyManager", money);
                shopObject.SetActive(true);
                if (shop.ProductCount == 0) Initialize(shop);
                Assert.That(shop.RegisterPlayer("A"), Is.True);
                Assert.That(shop.RegisterPlayer("B"), Is.True);
                Assert.That(shop.Purchase("A", "bow", 1).Status, Is.EqualTo(ShopState.PurchaseStatus.Success));
                Assert.That(shop.Purchase("B", "bow", 1).Status, Is.EqualTo(ShopState.PurchaseStatus.Success));

                var managerObject = Child(root, "Item use");
                manager = (MonoBehaviour)managerObject.AddComponent(ManagerType);
                var settings = new SerializedObject(manager);
                settings.FindProperty("shopManager").objectReferenceValue = shop;
                settings.FindProperty("useCooldown").floatValue = 0;
                var bindings = settings.FindProperty("projectiles");
                for (int i = 0; i < ItemIds.Length; i++)
                {
                    var prototype = Child(root, ItemIds[i] + " prototype");
                    var projectile = prototype.AddComponent(ProjectileType);
                    var profile = new SerializedObject(projectile);
                    profile.FindProperty("speed").floatValue = 7;
                    profile.FindProperty("upwardSpeed").floatValue = 0;
                    profile.FindProperty("useGravity").boolValue = false;
                    profile.ApplyModifiedPropertiesWithoutUndo();
                    var binding = bindings.GetArrayElementAtIndex(i);
                    binding.FindPropertyRelative("itemId").stringValue = ItemIds[i];
                    binding.FindPropertyRelative("prefab").objectReferenceValue = projectile;
                }
                settings.ApplyModifiedPropertiesWithoutUndo();
                managerObject.SetActive(true);
                if (!(bool)ManagerType.GetMethod("IsConfiguredFor").Invoke(manager, new object[] { shop }))
                    Initialize(manager);
                var register = ManagerType.GetMethod("RegisterPlayer");
                Assert.That(register.Invoke(manager, new object[] { "A" }), Is.True);
                Assert.That(register.Invoke(manager, new object[] { "B" }), Is.True);
                var use = ManagerType.GetMethod("Use");

                var first = (ItemUseState.UseResult)use.Invoke(manager,
                    new object[] { "A", "bow", 1, new Ray(Vector3.zero, Vector3.forward), 0, 0, true });
                Assert.That(first.ShouldLaunch, Is.True);
                var bodies = manager.GetComponentsInChildren<Rigidbody>();
                Assert.That(bodies, Has.Length.EqualTo(1));
                var body = bodies[0];
                Assert.That(body.linearVelocity.z, Is.EqualTo(7).Within(0.001f));
                var start = body.position;
                physics.Simulate(0.02f);
                Assert.That(body.position.z, Is.GreaterThan(start.z + 0.1f));
                Assert.That(shop.TryGetQuantity("A", "bow", out int quantityA), Is.True);
                Assert.That(quantityA, Is.Zero);

                // A disconnected shot returns to the pool; B must get real motion,
                // not A's velocity or the zero velocity restored during activation.
                Assert.That(ManagerType.GetMethod("RemovePlayer").Invoke(manager, new object[] { "A" }), Is.True);
                Assert.That(body.gameObject.activeSelf, Is.False);
                var second = (ItemUseState.UseResult)use.Invoke(manager,
                    new object[] { "B", "bow", 1, new Ray(Vector3.zero, Vector3.right), 0, 0, true });
                Assert.That(second.ShouldLaunch, Is.True);
                bodies = manager.GetComponentsInChildren<Rigidbody>();
                Assert.That(bodies, Has.Length.EqualTo(1));
                Assert.That(bodies[0], Is.SameAs(body));
                Assert.That(body.linearVelocity.x, Is.EqualTo(7).Within(0.001f));
                Assert.That(body.linearVelocity.z, Is.Zero.Within(0.001f));
                start = body.position;
                physics.Simulate(0.02f);
                Assert.That(body.position.x, Is.GreaterThan(start.x + 0.1f));
                Assert.That(shop.TryGetQuantity("B", "bow", out int quantityB), Is.True);
                Assert.That(quantityB, Is.Zero);
            }
            finally
            {
                if (manager != null)
                {
                    ManagerType.GetMethod("Clear").Invoke(manager, null);
                    // Runtime pools use deferred Destroy; remove inactive children
                    // first so EditMode cleanup never invokes it on live objects.
                    for (int i = manager.transform.childCount - 1; i >= 0; i--)
                        Object.DestroyImmediate(manager.transform.GetChild(i).gameObject);
                }
                Object.DestroyImmediate(root);
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }
    }
}
