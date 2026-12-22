using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class BreakDeckTests
{
    [Fact]
    public void BreaksAreFilledExactlyWithoutRepeats()
    {
        var rng = new Random(3);
        for (var round = 0; round < 60; round++)
        {
            var supply = new BreakSupply(
                Enumerable.Range(0, rng.Next(1, 120)).Select(i => new BreakClip(rng.Next(3, 120), $"Clip {i}", FileIndex: i, IsFallback: i % 5 == 0)),
                maxBreakSeconds: 180);
            var deck = new BreakDeck(supply, round);
            for (var i = 0; i < 40; i++)
            {
                var length = supply.Fill(rng.Next(181));

                var clips = deck.Take(length);

                Assert.Equal(length, clips.Sum(c => c.Seconds));
                Assert.Equal(clips.Count, clips.Distinct().Count());
            }
        }
    }

    [Fact]
    public void EveryClipHasItsTurn()
    {
        var supply = new BreakSupply(Enumerable.Range(0, 30).Select(i => new BreakClip(30, $"Clip {i}", FileIndex: i)), 180);
        var deck = new BreakDeck(supply, 1);

        // 10 breaks of 3 clips: all 30 play once before any plays again
        var played = Enumerable.Range(0, 10).SelectMany(_ => deck.Take(90)).ToList();

        Assert.Equal(30, played.Distinct().Count());
    }

    [Theory]
    // Only one of these comes close to the usual 75 s; it must not play in every break
    [InlineData(44, "76 118 124 131 139 142 146 150 155 160")]
    [InlineData(22, "76 118 124 131 139 142 146 150 155 160")]
    [InlineData(62, "30 74 41 88 97 102 65 55")]
    public void ClipsGetARestBetweenBreaks(int minutes, string lengths)
    {
        var clips = lengths.Split(' ').Select((s, i) => new BreakClip(int.Parse(s), $"Clip {i}", FileIndex: i)).ToList();
        var supply = new BreakSupply(clips, 180);
        var planner = BreakPlanner.ForChannel(supply);
        var deck = new BreakDeck(supply, 5);
        var clock = new ScheduleClock(TimeZoneInfo.Utc);
        var at = new DateTime(2026, 3, 10, 6, 0, 0, DateTimeKind.Utc);
        var played = new List<BreakClip>();
        var breakCount = 0;
        var repeats = 0;
        while (played.Count < 200)
        {
            var plan = deck.PlanSlot(planner, minutes * TimeSpan.TicksPerMinute, at, clock);
            var breaks = deck.Draw(plan, planner);

            Assert.Equal(plan.MidBreaks.Count + 1, breaks.Length);
            Assert.All(breaks, b => Assert.InRange(b.Sum(c => c.Seconds), 0, 180));
            Assert.All(breaks[..^1], b => Assert.True(b.Sum(c => c.Seconds) >= 15));
            var card = (plan.Breaks.Sum(b => b.Ticks) / TimeSpan.TicksPerSecond) - breaks.Sum(b => b.Sum(c => c.Seconds));
            Assert.InRange(card, 0, 30);

            var inShow = breaks.SelectMany(b => b).ToList();
            Assert.Equal(inShow.Count, inShow.Distinct().Count());
            repeats += played.Count > 0 && inShow.Count > 0 && played[^1] == inShow[0] ? 1 : 0;
            played.AddRange(inShow);
            breakCount += breaks.Length;
            at = at.AddTicks(plan.SlotTicks);
        }

        // Never twice within a show, hardly ever twice in a row, no favourites
        Assert.True(repeats <= 3, $"{repeats} repeats");
        Assert.All(clips, c => Assert.True(played.Count(p => p == c) <= breakCount / 2));
        Assert.True(played.Distinct().Count() > clips.Count / 2);
    }

    [Fact]
    public void FallbackClipsOnlyHelpOut()
    {
        BreakClip[] clips = [new(30, "A", FileIndex: 0), new(30, "B", FileIndex: 1), new(30, "C", FileIndex: 2, IsFallback: true)];
        var deck = new BreakDeck(new BreakSupply(clips, 180), 1);

        for (var i = 0; i < 10; i++)
        {
            Assert.DoesNotContain(deck.Take(60), c => c.IsFallback);
        }

        Assert.Contains(deck.Take(90), c => c.IsFallback);
    }
}
