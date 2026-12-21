using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class ScheduleDayFitTests
{
    [Fact]
    public void KnowsWhichStretchesCanBeFilled()
    {
        var rng = new Random(11);
        for (var round = 0; round < 40; round++)
        {
            var slots = Enumerable.Range(0, rng.Next(1, 4)).Select(_ => RandomSlots(rng)).ToList();
            var fit = new DayFit(400, slots);
            var lengths = slots.SelectMany(s => s.Ranges).SelectMany(r => Enumerable.Range(r.From, r.To - r.From + 1)).ToHashSet();
            var expected = new bool[401];
            expected[0] = true;
            for (var r = 1; r <= 400; r++)
            {
                expected[r] = lengths.Any(l => l <= r && expected[r - l]);
            }

            Assert.Equal(expected, Enumerable.Range(0, 401).Select(fit.CanFill));
            for (var r = 1; r <= 400; r++)
            {
                foreach (var item in slots)
                {
                    var usable = item.Ranges.SelectMany(x => Enumerable.Range(x.From, x.To - x.From + 1)).Where(l => l <= r && expected[r - l]).ToList();
                    Assert.Equal(usable.Count > 0, fit.Fits(item, r));
                    if (usable.Count > 0)
                    {
                        var wish = rng.Next(1, 120);
                        Assert.Equal(usable.Min(l => Math.Abs(l - wish)), Math.Abs(fit.NearestSlot(item, r, wish) - wish));
                    }
                }
            }
        }
    }

    [Fact]
    public void FillingWithoutRepeatsUsesEachItemOnce()
    {
        var rng = new Random(12);
        var answers = new HashSet<bool>();
        for (var round = 0; round < 300; round++)
        {
            var items = Enumerable.Range(0, rng.Next(2, 10)).Select(_ => rng.Next(40, 80)).Select(l => new SlotLengths(l, [(l, l + rng.Next(3))])).ToList();
            var sums = new HashSet<int> { 0 };
            foreach (var item in items)
            {
                sums.UnionWith(sums.SelectMany(s => Enumerable.Range(item.Ranges[0].From, item.Ranges[0].To - item.Ranges[0].From + 1).Select(l => s + l)).ToList());
            }

            var from = rng.Next(100, 250);
            var to = from + rng.Next(12);
            var expected = Enumerable.Range(from, to - from + 1).All(sums.Contains);

            Assert.Equal(expected, DayFit.CanFillWithoutRepeats(items, from, to));
            answers.Add(expected);
        }

        Assert.Equal(2, answers.Count);
    }

    [Fact]
    public void NightShowsStayInsideTheNight()
    {
        // 10 s day shows, 7 s night shows between 50 s and 20 s before the end
        var day = Exactly(10);
        var night = Exactly(7);
        var fit = new DayFit(100, [day], new NightSlots([night], StartsBeforeEnd: 50, EndsBeforeEnd: 20));

        Assert.True(fit.CanFill(20));
        Assert.False(fit.CanFill(17));
        Assert.True(fit.CanFill(27));
        Assert.True(fit.CanFill(48));
        // 7 s could follow 48 s, but that would start before the night does
        Assert.False(fit.CanFill(55));
        Assert.True(fit.CanFill(58));
        Assert.True(fit.Fits(night, 27, keepSeconds: 20));
        Assert.False(fit.Fits(night, 17, keepSeconds: 20));
    }

    private static SlotLengths Exactly(int seconds) => new(seconds, [(seconds, seconds)]);

    private static SlotLengths RandomSlots(Random rng)
    {
        var air = rng.Next(20, 90);
        var from = air + rng.Next(2, 6);
        return rng.Next(2) == 0 ? Exactly(air) : new SlotLengths(air, [(air, air), (from, from + rng.Next(0, 4))]);
    }
}
