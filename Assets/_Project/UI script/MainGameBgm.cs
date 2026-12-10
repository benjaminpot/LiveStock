using Fusion;
using UnityEngine;

[RequireComponent(typeof(AudioSource))]
public sealed class MainGameBgm : MonoBehaviour
{
    [SerializeField] private AudioClip crazyBgm;

    private AudioSource bgmSource;
    private AudioClip normalBgm;
    private NetworkRunner runner;
    private bool roundResultShown;

    public static void StopForRoundResult(NetworkRunner localRunner)
    {
        var marker = FlowSceneMarker.For(localRunner);
        if (marker == null || marker.Stage != 2) return;

        foreach (var bgm in FindObjectsByType<MainGameBgm>(FindObjectsSortMode.None))
        {
            if (bgm.gameObject.scene != marker.gameObject.scene) continue;
            bgm.roundResultShown = true;
            bgm.bgmSource.Stop();
        }
    }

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

        var round = LobbySessionState.For(runner);
        if (round != null && round.Phase == LobbySessionState.SessionPhase.Ended)
        {
            if (bgmSource.isPlaying) bgmSource.Stop();
            return;
        }

        if (roundResultShown)
        {
            if (round == null) return;
            // Any new-round phase releases the local stop latch, even if Lobby was skipped between frames.
            roundResultShown = false;
        }

        var world = NetworkWorld.For(runner);
        if (world == null || world.Object == null || !world.Object.IsValid)
            return;

        AudioClip nextClip = world.GatesOpening ? crazyBgm : normalBgm;
        if (nextClip == null || (bgmSource.clip == nextClip && bgmSource.isPlaying))
            return;

        bgmSource.clip = nextClip;
        bgmSource.Play();
    }
}
