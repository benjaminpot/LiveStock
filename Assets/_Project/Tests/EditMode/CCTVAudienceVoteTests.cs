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

    private static readonly Type KindType = VoteType.GetNestedType("EventKind", BindingFlags.NonPublic);

    private bool OpenChoice(double now)
    {
        var kinds = Enum.GetValues(KindType);
        var list = (System.Collections.IList)Activator.CreateInstance(typeof(System.Collections.Generic.List<>).MakeGenericType(KindType));
        foreach (var kind in kinds) list.Add(kind);
        return Call<bool>("TryOpenChoice", now, list);
    }

    private int RoundId => (int)VoteType.GetProperty("RoundId", Instance).GetValue(vote);
    private object Kind => VoteType.GetProperty("Kind", Instance).GetValue(vote);
    private bool Vote(int spectator, int choice, double now) => Call<bool>("TryVote", spectator, RoundId, choice, now);

    [Test]
    public void ChoiceVotePicksTheMostVotedEvent()
    {
        Assert.That(OpenChoice(100), Is.True);
        Assert.That(Vote(1, 2, 101), Is.True);
        Assert.That(Vote(2, 2, 101), Is.True);
        Assert.That(Vote(3, 1, 101), Is.True);
        Assert.That(Vote(3, 2, 102), Is.False, "one ballot per spectator");
        Assert.That(Vote(4, 99, 102), Is.False, "out-of-range option");
        Assert.That(Resolve(115), Is.True);
        Assert.That(Kind, Is.EqualTo(Enum.GetValues(KindType).GetValue(1)));
        Assert.That((int)VoteType.GetProperty("WinnerVotes", Instance).GetValue(vote), Is.EqualTo(2));
    }

    [Test]
    public void ChoiceVoteWithoutBallotsStillPicksAnEvent()
    {
        Assert.That(OpenChoice(100), Is.True);
        Assert.That(Resolve(115), Is.True);
        Assert.That(Enum.IsDefined(KindType, Kind), Is.True);
        Assert.That((int)VoteType.GetProperty("WinnerVotes", Instance).GetValue(vote), Is.EqualTo(0));
    }
}
