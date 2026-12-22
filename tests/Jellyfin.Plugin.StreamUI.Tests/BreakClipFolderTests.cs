using System.Buffers.Binary;
using System.Text;
using Jellyfin.Plugin.StreamUI.Configuration;
using Jellyfin.Plugin.StreamUI.Services;
using Jellyfin.Plugin.StreamUI.Services.Scheduling;

namespace Jellyfin.Plugin.StreamUI.Tests;

[Collection("Schedule")]
public sealed class BreakClipFolderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("stream-ui-clips").FullName;
    private readonly TimeZoneTests.RecordingLogger _log = new();

    public void Dispose()
    {
        foreach (var folder in Directory.GetDirectories(_folder, "*", new EnumerationOptions { IgnoreInaccessible = true }))
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void ReadsLengths()
    {
        Assert.Equal(15.015, Length("a.mp4", Mp4(Mvhd(0, 1000, 15015))));
        Assert.Equal(15.015, Length("b.mp4", Mp4(Mvhd(1, 1000, 15015))));
        // The media can come before the header, and boxes can use the long form
        Assert.Equal(20, Length("c.mov", [.. Box("ftyp", new byte[8]), .. LongBox("mdat", new byte[100]), .. Mp4(Mvhd(0, 600, 12000))]));
        // Fragmented files leave the usual field empty
        Assert.Equal(31, Length("d.mp4", Mp4([.. Mvhd(0, 1000, 0), .. Box("mvex", Box("mehd", [0, 0, 0, 0, .. U32(31000)]))])));
        Assert.Equal(31, Length("e.mp4", Mp4([.. Mvhd(0, 1000, uint.MaxValue), .. Box("mvex", Box("mehd", [1, 0, 0, 0, .. U64(31000)]))])));
        Assert.Equal(12.5, Length("f.webm", Webm(Element(0x4489, F64(12500)))));
        Assert.Equal(12.5, Length("g.webm", Webm([.. Element(0x2AD7B1, [0x0F, 0x42, 0x40]), .. Element(0x4489, F32(12500))])));
        // Half a millisecond per unit
        Assert.Equal(12.5, Length("h.webm", Webm([.. Element(0x4489, F32(25000)), .. Element(0x2AD7B1, [0x07, 0xA1, 0x20])])));
    }

    [Fact]
    public void DoesNotGuessLengths()
    {
        Assert.Null(Length("a.mp4", []));
        Assert.Null(Length("b.mp4", Encoding.ASCII.GetBytes("not a video at all")));
        Assert.Null(Length("c.mp4", Mp4(Mvhd(0, 1000, 0))));
        // Cut off in the middle of the header: the missing bytes must not be read as zeros
        Assert.Null(Length("d.mp4", Mp4(Mvhd(1, 1000, 15015))[..^78]));
        Assert.Null(Length("e.webm", Webm([])));
        Assert.Null(Length("f.webm", Webm(Element(0x4489, F64(double.NaN)))));
        Assert.Null(MediaLength.TryRead(Path.Combine(_folder, "missing.mp4")));

        // Damaged files end quickly, whatever is in them
        var rng = new Random(1);
        for (var i = 0; i < 300; i++)
        {
            var bytes = i % 2 == 0 ? Webm(Element(0x4489, F64(12500))) : Mp4(Mvhd(0, 1000, 15015));
            for (var j = 0; j < 6; j++) bytes[rng.Next(bytes.Length)] = (byte)rng.Next(256);
            _ = Length(i % 2 == 0 ? "x.webm" : "x.mp4", bytes);
        }
    }

    [Fact]
    public void ClipsKeepTheirNumbers()
    {
        AddClip("b.mp4", 30);
        AddClip("d.mp4", 45);
        var folder = new ClipFolder(_log);
        var before = folder.Scan(_folder);

        AddClip("a.mp4", 15);
        File.Delete(Path.Combine(_folder, "b.mp4"));
        var after = folder.Scan(_folder);

        Assert.Equal(["b", "d"], before.Select(c => c.Title));
        Assert.Equal(["a", "d"], after.Select(c => c.Title));
        Assert.Equal(before[1].Index, after[1].Index);
        Assert.Equal(3, before.Concat(after).Select(c => c.Index).Distinct().Count());
        Assert.EndsWith("b.mp4", folder.Get(before[0].Index)!.FilePath);
        Assert.EndsWith("a.mp4", folder.Get(after[0].Index)!.FilePath);
        Assert.Null(folder.Get(99));
        Assert.Null(folder.Get(-1));
    }

    [Fact]
    public void ReplacedFilesGetANewNumberAndLength()
    {
        AddClip("a.mp4", 30);
        var folder = new ClipFolder(_log);
        var before = folder.Scan(_folder).Single();

        AddClip("a.mp4", 45);
        File.SetLastWriteTimeUtc(Path.Combine(_folder, "a.mp4"), DateTime.UtcNow.AddMinutes(1));
        var after = folder.Scan(_folder).Single();

        Assert.NotEqual(before.Index, after.Index);
        Assert.Equal(TimeSpan.FromSeconds(45).Ticks, after.RuntimeTicks);
    }

    [Fact]
    public void SortsOutKidsClipsAndUnusableFiles()
    {
        AddClip("soda.mp4", 30);
        AddClip("Kids/juice.mp4", 30);
        AddClip("90s/kids/robots.mp4", 30);
        AddClip("Cereal_party.mp4", 30);
        AddClip("_quarantine/broken.mp4", 30);
        AddClip("readme.txt", 30);
        File.WriteAllBytes(Path.Combine(_folder, "damaged.mp4"), [1, 2, 3]);
        var folder = new ClipFolder(_log);

        var clips = folder.Scan(_folder);
        folder.Scan(_folder);

        Assert.Equal(["Cereal party", "juice", "robots", "soda"], clips.Select(c => c.Title).Order());
        Assert.Equal(["soda"], clips.Where(c => !c.IsKids).Select(c => c.Title));
        // Said once, not on every scan
        Assert.Contains("damaged.mp4", Assert.Single(_log.Warnings));
    }

    [Fact]
    public void AnUnreadableFolderHidesOnlyItsOwnClips()
    {
        // Permissions don't stop root, and Windows has other ones
        if (OperatingSystem.IsWindows() || Environment.UserName == "root") return;

        AddClip("a.mp4", 30);
        AddClip("locked/b.mp4", 30);
        AddClip("z/c.mp4", 30);
        File.SetUnixFileMode(Path.Combine(_folder, "locked"), UnixFileMode.None);

        var clips = new ClipFolder(_log).Scan(_folder);

        Assert.Equal(["a", "c"], clips.Select(c => c.Title));
        Assert.Contains("locked", Assert.Single(_log.Warnings));
    }

    [Fact]
    public void AMissingFolderIsReported()
    {
        Assert.Empty(new ClipFolder(_log).Scan(Path.Combine(_folder, "nowhere")));
        Assert.Single(_log.Warnings);
        Assert.Empty(new ClipFolder(_log).Scan(string.Empty));
        Assert.Single(_log.Warnings);
    }

    [Fact]
    public void TheSettingsPageLearnsWhatIsInTheFolder()
    {
        AddClip("general/soda.mp4", 30);
        AddClip("general/film.mp4", 400);
        AddClip("kids/juice.mp4", 30);
        var config = new PluginConfiguration { CommercialsFolderPath = _folder };
        var service = new BroadcastScheduleService(ScheduleTestLibrary.CreateDefault().Manager, _log, () => config);
        Assert.Equal(new(IsSet: true, IsFound: true, Playable: 2, ForKids: 1, WrongLength: 1), service.GetClipFolderStatus());

        // New files count at once, not only after the next look at the library
        AddClip("general/shoes.webm", 20);
        Assert.Equal(3, service.GetClipFolderStatus().Playable);

        config.CommercialsFolderPath = Path.Combine(_folder, "nowhere");
        Assert.Equal(new(IsSet: true, IsFound: false, 0, 0, 0), service.GetClipFolderStatus());

        config.CommercialsFolderPath = " ";
        Assert.Equal(new(IsSet: false, IsFound: false, 0, 0, 0), service.GetClipFolderStatus());
    }

    [Fact]
    public void ClipsPlayForAsLongAsTheyLast()
    {
        AddClip("a.webm", 17);
        AddClip("b.mp4", 42);
        AddClip("too long.mp4", 400);
        var config = new PluginConfiguration { CommercialsFolderPath = _folder, LiveTvTimeZone = "UTC" };
        var service = new BroadcastScheduleService(ScheduleTestLibrary.CreateDefault().Manager, _log, () => config);

        var from = new DateTime(2026, 3, 10, 6, 0, 0, DateTimeKind.Utc);
        var clips = ScheduleWalk.Channel(service, "ch-2", from, from.AddHours(12)).Where(s => s.Kind == "file").ToList();

        Assert.NotEmpty(clips);
        foreach (var clip in clips)
        {
            var file = service.GetCommercialByIndex((int)clip.Raw["current"]!["playback"]!["commercialIndex"]!)!;
            Assert.Equal(file.DurationSec, clip.Seconds);
            Assert.NotEqual("too long", file.Title);
        }
    }

    private double? Length(string name, byte[] content)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, content);
        return MediaLength.TryRead(path);
    }

    private void AddClip(string name, int seconds)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, name.EndsWith(".webm", StringComparison.Ordinal)
            ? Webm(Element(0x4489, F64(seconds * 1000)))
            : Mp4(Mvhd(0, 1000, (uint)seconds * 1000)));
    }

    private static byte[] Mp4(byte[] moov) => [.. Box("ftyp", new byte[8]), .. Box("moov", moov)];

    private static byte[] Mvhd(byte version, uint timescale, uint duration) => Box("mvhd", version == 0
        ? [0, 0, 0, 0, .. new byte[8], .. U32(timescale), .. U32(duration), .. new byte[80]]
        : [1, 0, 0, 0, .. new byte[16], .. U32(timescale), .. U64(duration), .. new byte[80]]);

    private static byte[] Box(string type, byte[] content) => [.. U32((uint)content.Length + 8), .. Encoding.ASCII.GetBytes(type), .. content];

    private static byte[] LongBox(string type, byte[] content) => [.. U32(1), .. Encoding.ASCII.GetBytes(type), .. U64((ulong)content.Length + 16), .. content];

    private static byte[] Webm(byte[] info) =>
    [
        .. Element(0x1A45DFA3, [0x42, 0x86, 0x81, 1]),
        // The size of the whole is unknown in live recordings
        0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
        .. Element(0xEC, new byte[40]),
        .. Element(0x1549A966, info),
        .. Element(0x1F43B675, new byte[50])
    ];

    private static byte[] Element(uint id, byte[] content)
        => [.. U32(id).SkipWhile(b => b == 0), (byte)(0x40 | (content.Length >> 8)), (byte)content.Length, .. content];

    private static byte[] U32(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] U64(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] F32(float value) => U32(BitConverter.SingleToUInt32Bits(value));

    private static byte[] F64(double value) => U64(BitConverter.DoubleToUInt64Bits(value));
}
