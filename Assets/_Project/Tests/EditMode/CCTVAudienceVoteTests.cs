using System;
using System.Reflection;
using NUnit.Framework;

public sealed class CCTVAudienceVoteTests
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type VoteType = Type.GetType("CCTVAudienceVote, Assembly-CSharp", true);
    private object vote;

    [SetUp]
    // The constructor takes optional timings (server_config.yml); pass the defaults explicitly.
    public void CreateBallot() => vote = Activator.CreateInstance(VoteType, Instance, null,
        new object[] { 15d, 60d, 5d }, null);

    private T Call<T>(string method, params object[] args) => (T)VoteType.GetMethod(method, Instance).Invoke(vote, args);
    private bool Open(double now, bool manual = false) => Call<bool>("TryOpen", now, false, manual);
    private bool Resolve(double now) => Call<bool>("Resolve", now, false);
    private int SecondsLeft(double now) => Call<int>("SecondsLeft", now);
    private int SecondsToNext(double now) => Call<int>("SecondsToNext", now);

    [Test]
    public void AutomaticIntervalIsMeasuredFromOpeningEvenIfResolutionIsLate()
    {
        Assert.That(Open(100), Is.True);
        Assert.That(SecondsLeft(100), Is.EqualTo(15));
        Assert.That(Resolve(114.999), Is.False);
        Assert.That(Resolve(120), Is.True);
        Assert.That(SecondsToNext(120), Is.EqualTo(40));
        Assert.That(Open(159.999), Is.False);
        Assert.That(Open(160), Is.True);
    }

    [Test]
    public void ManualOpeningBypassesCooldownButDoesNotReplaceAnActiveVote()
    {
        Assert.That(Open(100), Is.True);
        Assert.That(Open(112, manual: true), Is.False);
        Assert.That(SecondsLeft(112), Is.EqualTo(3));
        Assert.That(Resolve(115), Is.True);
        Assert.That(SecondsToNext(115), Is.EqualTo(45));
        Assert.That(Open(130, manual: true), Is.True);
        Assert.That(SecondsLeft(130), Is.EqualTo(15));
        Assert.That(Resolve(145), Is.True);
        Assert.That(Open(160), Is.False);
        Assert.That(Open(190), Is.True);
    }
}
