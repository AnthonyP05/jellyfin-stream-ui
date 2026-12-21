using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class BreakPlannerTests
{
    private const long Second = TimeSpan.TicksPerSecond;
    private const long Minute = TimeSpan.TicksPerMinute;

    private static readonly ScheduleClock Clock = new(TimeZoneInfo.Utc);
    private static readonly DateTime OnTheHour = new(2026, 3, 10, 20, 0, 0, DateTimeKind.Utc);

    // Enough clips of common lengths to fill any break to the second
    private static readonly int[] Plenty = Enumerable.Repeat(new[] { 10, 15, 20, 30, 45, 60, 17, 31 }, 8).SelectMany(s => s).ToArray();

    /// <summary>Each break in seconds, the one after the show last. All start on the hour.</summary>
    [Theory]
    // 8 min to fill: three breaks of up to 180 s do it, with acts of 7+ min
    [InlineData(22, 180, "159 159 158", 30)]
    [InlineData(22, 300, "239 239", 30)]
    // At 120 s it would take four breaks and acts under 7 min, so the slot ends unaligned with modest breaks
    [InlineData(22, 120, "75 75", 0)]
    [InlineData(22, 60, "60 60", 0)]
    [InlineData(44, 180, "159 159 158 158 158 158", 60)]
    [InlineData(44, 120, "75 75 75 75", 0)]
    // Filling up to 1:30 would take 31% of the slot
    [InlineData(62, 180, "75 75 75", 0)]
    [InlineData(62, 600, "75 75 75", 0)]
    // 25 min to fill: seven breaks of 180 s are the most with 12-minute acts, and not enough
    [InlineData(95, 180, "75 75 75 75", 0)]
    [InlineData(95, 300, "299 299 298 298 298", 120)]
    [InlineData(110, 180, "149 149 148 148", 120)]
    [InlineData(110, 120, "119 119 118 118 118", 120)]
    // Already ends on the mark
    [InlineData(90, 180, "0", 90)]
    // Too short for a mid-show break
    [InlineData(11, 180, "75", 0)]
    [InlineData(13, 600, "75", 0)]
    public void PlentifulClips(int minutes, int maxBreak, string breaks, int alignedSlotMinutes)
    {
        var plan = BreakPlanner.ForChannel(Supply(maxBreak, Plenty)).Plan(minutes * Minute, OnTheHour, Clock);

        Assert.Equal(breaks, Describe(plan));
        if (alignedSlotMinutes > 0)
        {
            Assert.Equal(alignedSlotMinutes * Minute, plan.SlotTicks);
        }
        else
        {
            Assert.NotEqual(0, OnTheHour.AddTicks(plan.SlotTicks).Ticks % (30 * Minute));
        }
    }

    [Theory]
    // One 30 s clip can fill 30 s of a break, however long breaks may be
    [InlineData(22, "30 30")]
    [InlineData(44, "30 30 30 30")]
    [InlineData(110, "30 30 30 30 30")]
    public void ShortSupplyMakesShortBreaks(int minutes, string breaks)
    {
        var plan = BreakPlanner.ForChannel(Supply(180, 30)).Plan(minutes * Minute, OnTheHour, Clock);

        Assert.Equal(breaks, Describe(plan));
        Assert.All(plan.Breaks, b => Assert.Equal(0, b.CardTicks));
    }

    [Fact]
    public void LongTrailersPlayWhole()
    {
        // Nothing close to 75 s: one whole trailer per break instead of a cut one or a card
        var plan = BreakPlanner.ForChannel(Supply(180, 140, 152)).Plan(44 * Minute, OnTheHour, Clock);

        Assert.Equal("140 140 140 140", Describe(plan));
    }

    [Fact]
    public void ClipsLongerThanTheMaximumAreNotUsed()
    {
        var supply = Supply(60, 61, 90);

        Assert.True(supply.IsEmpty);
        Assert.Equal(0, supply.Fill(60));
    }

    [Theory]
    [InlineData(22)]
    [InlineData(44)]
    [InlineData(150)]
    public void NothingToPlayMeansOneShortCardBetweenShows(int minutes)
    {
        var planner = BreakPlanner.ForChannel(Supply(180));

        var plan = planner.Plan(minutes * Minute, OnTheHour.AddSeconds(100), Clock);

        Assert.Empty(plan.MidBreaks);
        Assert.Equal(0, plan.EndBreak.ClipTicks);
        Assert.Equal(15 * Second, plan.EndBreak.CardTicks);
    }

    [Theory]
    // The card stretches to reach the next half hour, but never past 30 s
    [InlineData(30, 30)]
    [InlineData(22, 22)]
    [InlineData(31, 15)]
    public void StationCardReachesForTheMark(int secondsToMark, int card)
    {
        var plan = BreakPlanner.ForChannel(Supply(180)).Plan(22 * Minute, OnTheHour.AddSeconds((8 * 60) - secondsToMark), Clock);

        Assert.Equal(card * Second, plan.EndBreak.CardTicks);
    }

    [Fact]
    public void WithoutBreaksShowsRunBackToBack()
    {
        var runtime = (44 * Minute) + 1234567;

        var plan = BreakPlanner.WithoutBreaks.Plan(runtime, OnTheHour, Clock);

        Assert.Empty(plan.MidBreaks);
        Assert.Equal(0, plan.EndBreak.Ticks);
        // A runtime is rounded up to a whole second and never cut
        Assert.Equal((44 * Minute) + Second, plan.SlotTicks);
        Assert.Equal([(2641, 2641)], BreakPlanner.WithoutBreaks.Lengths(runtime).Ranges);
    }

    [Theory]
    // 118 min leaves 120 s to the quarter hour, 116 min leaves 240 s, which is over the maximum
    [InlineData(118, "120", true)]
    [InlineData(116, "75", false)]
    [InlineData(44, "60", true)]
    public void PremiumChannelsBreakOnlyAfterTheFilm(int minutes, string breaks, bool onQuarterHour)
    {
        var plan = BreakPlanner.ForPremiumChannel(Supply(180, Plenty)).Plan(minutes * Minute, OnTheHour, Clock);

        Assert.Empty(plan.MidBreaks);
        Assert.Equal(breaks, Describe(plan));
        Assert.Equal(onQuarterHour, plan.SlotTicks % (15 * Minute) == 0);
    }

    [Fact]
    public void MarksAreLocal()
    {
        // Kathmandu is 5:45 ahead of UTC, so its half hours are :15 and :45 in UTC
        var clock = ScheduleClock.ForZone("Asia/Kathmandu");
        var start = new DateTime(2026, 3, 10, 12, 15, 0, DateTimeKind.Utc);

        var plan = BreakPlanner.ForChannel(Supply(180, Plenty)).Plan(22 * Minute, start, clock);

        Assert.Equal(30 * Minute, plan.SlotTicks);
        Assert.Equal(0, clock.ToLocal(start.AddTicks(plan.SlotTicks)).Minute % 30);
    }

    /// <summary>
    /// The rules, checked on thousands of combinations of runtime (2 min to 5 h), maximum, clips and start time.
    /// </summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void EveryPlanKeepsTheRules(int seed, bool premium)
    {
        var rng = new Random(seed);
        var aligned = 0;
        for (var round = 0; round < 60; round++)
        {
            var maxBreak = new[] { 30, 60, 75, 120, 180, 300, 600 }[rng.Next(7)];
            var clips = RandomClips(rng);
            var supply = Supply(maxBreak, clips);
            var planner = premium ? BreakPlanner.ForPremiumChannel(supply) : BreakPlanner.ForChannel(supply);
            for (var i = 0; i < 60; i++)
            {
                var runtime = (long)((2 + (rng.NextDouble() * rng.NextDouble() * 298)) * Minute);
                var start = OnTheHour.AddSeconds(rng.Next(3600));

                var plan = planner.Plan(runtime, start, Clock);

                CheckRules(plan, runtime, maxBreak, clips, premium);
                Assert.Contains(planner.Lengths(runtime).Ranges, r => r.From <= plan.SlotTicks / Second && r.To >= plan.SlotTicks / Second);
                Assert.Contains(
                    planner.Lengths(runtime).Ranges,
                    r => r.From <= planner.PlanUsual(runtime).SlotTicks / Second && r.To >= planner.PlanUsual(runtime).SlotTicks / Second);
                var isAligned = start.AddTicks(plan.SlotTicks).Ticks % ((premium ? 15 : 30) * Minute) == 0;
                aligned += isAligned ? 1 : 0;
                if (!isAligned && clips.Length >= 60)
                {
                    // Plenty of clips but no mark in reach, so the breaks stay modest
                    Assert.All(plan.Breaks, b => Assert.InRange(b.Ticks, 0, 75 * Second));
                }
            }
        }

        // The checks above would also pass for a planner that never aligns anything
        Assert.InRange(aligned, 300, 3300);
    }

    [Fact]
    public void EveryLengthOnOfferCanBePlanned()
    {
        var rng = new Random(4);
        for (var round = 0; round < 40; round++)
        {
            var maxBreak = new[] { 30, 75, 180, 300 }[rng.Next(4)];
            var clips = RandomClips(rng);
            var planner = BreakPlanner.ForChannel(Supply(maxBreak, clips));
            // Runtimes between two whole seconds share their lengths; try the edges
            var runtime = (rng.Next(120, 9000) * Second) + new[] { 0, 1, Second - 1 }[rng.Next(3)];

            foreach (var (from, to) in planner.Lengths(runtime).Ranges)
            {
                for (var slot = from; slot <= to; slot += Math.Max(1, (to - from) / 25))
                {
                    var plan = planner.Plan(runtime, slot - BreakPlanner.AirSeconds(runtime));

                    Assert.NotNull(plan);
                    Assert.Equal(slot * Second, plan.SlotTicks);
                    CheckRules(plan, runtime, maxBreak, clips, premium: false);
                }
            }
        }
    }

    [Fact]
    public void MarkIsUsedWheneverTheRulesAllowIt()
    {
        var rng = new Random(5);
        var planner = BreakPlanner.ForChannel(Supply(180, Plenty));
        for (var i = 0; i < 3000; i++)
        {
            var runtime = rng.Next(120, 18000) * Second;
            var start = OnTheHour.AddSeconds(rng.Next(3600));
            var toMark = (int)((1800 - ((start.AddTicks(runtime).Ticks / Second) % 1800)) % 1800);
            var minAct = runtime < 50 * Minute ? 7 : 12;
            var mostBreaks = Math.Max(1, runtime / Minute / minAct);
            var fits = toMark <= (mostBreaks * 180) + ((mostBreaks - 1) * 2)
                && toMark <= 0.27 * ((runtime / Second) - 1 + toMark);

            var plan = planner.Plan(runtime, start, Clock);

            Assert.Equal(fits, start.AddTicks(plan.SlotTicks).Ticks % (30 * Minute) == 0);
        }
    }

    [Theory]
    [InlineData(14, 2)]
    [InlineData(22, 3)]
    [InlineData(49, 7)]
    [InlineData(50, 4)]
    [InlineData(110, 9)]
    [InlineData(300, 25)]
    public void ActsAreNeverTooShortAndAddUp(int minutes, int acts)
    {
        var runtime = (minutes * Minute) + 7654321;
        for (var seed = 0; seed < 50; seed++)
        {
            var lengths = BreakPlanner.SplitIntoActs(runtime, acts, new Random(seed));

            Assert.Equal(acts, lengths.Length);
            Assert.Equal(runtime, lengths.Sum());
            Assert.All(lengths, l => Assert.True(l >= (minutes < 50 ? 7 : 12) * Minute, $"{TimeSpan.FromTicks(l)}"));
            Assert.All(lengths[..^1], l => Assert.Equal(0, l % Second));
        }
    }

    // Written against the rules, not the planner's constants
    private static void CheckRules(SlotPlan plan, long runtime, int maxBreak, int[] clips, bool premium)
    {
        var breakSeconds = plan.Breaks.Sum(b => b.Ticks) / Second;
        var slotSeconds = plan.SlotTicks / Second;
        Assert.Equal(0, plan.SlotTicks % Second);

        // The slot is the whole item, the breaks, and a 2 s recap after each mid-show break
        Assert.Equal((runtime + Second - 1) / Second, slotSeconds - breakSeconds - (2 * plan.MidBreaks.Count));

        Assert.All(plan.Breaks, b => Assert.InRange(b.Ticks, 0, maxBreak * Second));
        Assert.All(plan.MidBreaks, b => Assert.True(b.CardTicks == 0 && b.ClipTicks >= 15 * Second));
        Assert.InRange(plan.EndBreak.CardTicks, 0, 30 * Second);
        Assert.True(breakSeconds <= 0.27 * slotSeconds, $"{breakSeconds} s of breaks in a {slotSeconds} s slot");

        var acts = plan.MidBreaks.Count + 1;
        if (premium || runtime < 14 * Minute || clips.All(c => c > maxBreak))
        {
            Assert.Equal(1, acts);
        }
        else if (acts > 1)
        {
            Assert.True(runtime / acts >= (runtime < 50 * Minute ? 7 : 12) * Minute);
        }

        // Every break is made of whole clips, none of them twice
        if (clips.Length <= 8)
        {
            var sums = Enumerable.Range(0, 1 << clips.Length)
                .Select(set => clips.Where((_, i) => (set & (1 << i)) != 0).Sum(c => (long)c))
                .ToHashSet();
            Assert.All(plan.Breaks, b => Assert.Contains(b.ClipTicks / Second, sums));
        }
    }

    private static int[] RandomClips(Random rng) => rng.Next(5) switch
    {
        0 => [],
        1 => [rng.Next(3, 200)],
        2 => [.. Enumerable.Range(0, rng.Next(2, 8)).Select(_ => rng.Next(5, 200))],
        3 => [.. Enumerable.Repeat(30, rng.Next(2, 8))],
        _ => Plenty
    };

    private static string Describe(SlotPlan plan) => string.Join(' ', plan.Breaks.Select(b => b.Ticks / Second));

    private static BreakSupply Supply(int maxBreak, params int[] seconds)
        => new(seconds.Select((s, i) => new BreakClip(s, $"Clip {i}", FileIndex: i)), maxBreak);
}
