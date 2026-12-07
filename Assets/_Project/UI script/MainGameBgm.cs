using Fusion;
using UnityEngine;

[RequireComponent(typeof(AudioSource))]
public sealed class MainGameBgm : MonoBehaviour
{
    [SerializeField] private AudioClip crazyBgm;

    private AudioSource bgmSource;
    private AudioClip normalBgm;
    private NetworkRunner runner;

    private void Awake()
    {
        bgmSource = GetComponent<AudioSource>();
        normalBgm = bgmSource.clip;
    }

    private void Update()
    {
        if (runner == null || !runner.IsRunning)
        {
            foreach (var candidate in NetworkRunner.Instances)
            {
                if (candidate == null || !candidate.IsRunning)
                    continue;

                var marker = FlowSceneMarker.For(candidate);
                if (marker != null && marker.gameObject.scene == gameObject.scene)
                {
                    runner = candidate;
                    break;
                }
            }
        }

        if (runner == null || !runner.IsRunning)
            return;

        var world = NetworkWorld.For(runner);
        if (world == null || world.Object == null || !world.Object.IsValid)
            return;

        AudioClip nextClip = world.GatesOpening ? crazyBgm : normalBgm;
        if (nextClip == null || bgmSource.clip == nextClip)
            return;

        bgmSource.clip = nextClip;
        bgmSource.Play();
    }
}