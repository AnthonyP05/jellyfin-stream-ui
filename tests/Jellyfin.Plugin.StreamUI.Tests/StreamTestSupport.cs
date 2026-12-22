using System.Globalization;
using Jellyfin.Plugin.StreamUI.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.StreamUI.Tests;

/// <summary>A test that starts the shell scripts of <see cref="FakeEncoder"/>, so it needs a Unix shell.</summary>
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Needs /bin/sh for the fake encoder.";
        }
    }
}

/// <inheritdoc cref="UnixFactAttribute"/>
public sealed class UnixTheoryAttribute : TheoryAttribute
{
    public UnixTheoryAttribute()
    {
        if (OperatingSystem.IsWindows())
        {
            Skip = "Needs /bin/sh for the fake encoder.";
        }
    }
}

/// <summary>
/// Classes that start encoder scripts share one <see cref="FakeEncoder"/> and run one after the other: Linux refuses
/// to start a script while another test is still writing one.
/// </summary>
[CollectionDefinition(Name)]
public sealed class StreamTestCollection : ICollectionFixture<FakeEncoder>
{
    public const string Name = "Live TV streams";
}

/// <summary>A clock that only moves when a test says so.</summary>
internal sealed class ManualTime : TimeProvider
{
    private long _ticks = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc).Ticks;

    public DateTime UtcNow => GetUtcNow().UtcDateTime;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);

    public void Advance(double seconds) => Interlocked.Add(ref _ticks, TimeSpan.FromSeconds(seconds).Ticks);
}

/// <summary>
/// Stands in for FFmpeg: a shell script that writes a playlist with three one-second segments and then waits for
/// "q" like the real one. All scripts are written before the first one is started.
/// </summary>
public sealed class FakeEncoder : IDisposable
{
    public FakeEncoder()
    {
        Root = Directory.CreateTempSubdirectory("sui-stream-tests").FullName;
        MediaFile = Path.Combine(Root, "programme.mkv");
        File.WriteAllText(MediaFile, "not a real video");

        Working = WriteScript("working", $"{WriteStream()}\nread line\n");
        Long = WriteScript("long", $"{WriteStream(40, 1.5)}\nread line\n");
        Copying = WriteScript(
            "copying",
            """
            echo "$*" > args
            printf data > init.mp4
            printf '#EXTM3U\n#EXT-X-MEDIA-SEQUENCE:0\n#EXTINF:2.5,\nseg0.mp4\n' > index.m3u8
            sleep 0.5
            cp index.m3u8 index.tmp
            printf '#EXTINF:6.5,\nseg1.mp4\n' >> index.tmp
            mv index.tmp index.m3u8
            read line

            """);
        Slow = WriteScript("slow", $"sleep 0.6\n{WriteStream()}\nread line\n");
        Failing = WriteScript("failing", "echo broken >&2\nexit 1\n");
        FailingWithVaapi = WriteScript("failing-vaapi", $"case \"$*\" in *h264_vaapi*) exit 1;; esac\n{WriteStream()}\nread line\n");
        StuckWithVaapi = WriteScript("stuck-vaapi", $"case \"$*\" in *h264_vaapi*) read line; exit 0;; esac\n{WriteStream()}\nread line\n");
    }

    public string Root { get; }

    public string MediaFile { get; }

    public string Working { get; }

    /// <summary>Gets a script that writes 40 segments of 1.5 seconds.</summary>
    public string Long { get; }

    /// <summary>Gets a script that writes segments of uneven length one after the other, like FFmpeg does for copied video.</summary>
    public string Copying { get; }

    public string Slow { get; }

    public string Failing { get; }

    public string FailingWithVaapi { get; }

    /// <summary>Gets a script that keeps running with VAAPI without ever writing a segment.</summary>
    public string StuckWithVaapi { get; }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    private static string WriteStream(int segments = 3, double seconds = 1) =>
        $$"""
        echo $$ > pid
        printf data > init.mp4
        printf '#EXTM3U\n#EXT-X-MEDIA-SEQUENCE:0\n' > index.tmp
        i=0
        while [ $i -lt {{segments}} ]; do
          printf data$i > seg$i.mp4
          printf '#EXTINF:{{seconds.ToString(CultureInfo.InvariantCulture)}},\nseg%d.mp4\n' $i >> index.tmp
          i=$((i+1))
        done
        mv index.tmp index.m3u8
        """;

    private string WriteScript(string name, string body)
    {
        var path = Path.Combine(Root, name + ".sh");
        File.WriteAllText(path, "#!/bin/sh\n" + body);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }
}

/// <summary>A stream service whose schedule, encoder and clock are controlled by the test.</summary>
internal sealed class StreamHarness : IDisposable
{
    private readonly FakeEncoder _encoder;
    private int _resolved;

    public StreamHarness(FakeEncoder encoder, string script, bool vaapi = false, bool canToneMap = true)
    {
        _encoder = encoder;
        Schedule = channelId => Target(channelId);
        TempRoot = Path.Combine(encoder.Root, "live-" + Guid.NewGuid().ToString("N"));
        Service = new LiveChannelStreamService(
            (channelId, _, _) =>
            {
                Interlocked.Increment(ref _resolved);
                return Schedule(channelId);
            },
            () => LiveTvEnabled,
            () => script,
            "aac",
            canToneMap,
            vaapi,
            TempRoot,
            Time,
            NullLogger<LiveChannelStreamService>.Instance);
    }

    public ManualTime Time { get; } = new();

    public bool LiveTvEnabled { get; set; } = true;

    public string TempRoot { get; }

    public LiveChannelStreamService Service { get; }

    /// <summary>Gets or sets what the schedule says is on a channel right now.</summary>
    public Func<string, BroadcastScheduleService.SharedStreamTarget?> Schedule { get; set; }

    public int ScheduleLookups => _resolved;

    public BroadcastScheduleService.SharedStreamTarget Target(
        string channelId,
        string segmentKey = "segment-1",
        double offsetSec = 0,
        double remainingSec = 1800)
        => new(
            channelId,
            segmentKey,
            _encoder.MediaFile,
            offsetSec,
            remainingSec,
            VideoStreamIndex: 0,
            AudioStreamIndex: 0,
            VideoCodec: "hevc",
            Is10BitVideo: false,
            HdrTransfer: string.Empty,
            VideoWidth: 1920,
            VideoHeight: 1080,
            IsH264CopySafe: false,
            VideoBitrate: 3_500_000);

    public Task<LiveChannelStreamService.LivePlaylist> Watch(
        string channelId,
        string segmentKey = "segment-1",
        bool ads = true,
        CancellationToken ct = default)
        => Service.GetLivePlaylistAsync(channelId, ads, segmentKey, "?q=1", ct).WaitAsync(TimeSpan.FromSeconds(30));

    public void Dispose() => Service.Dispose();
}

internal static class StreamTestExtensions
{
    /// <summary>The session folder name inside a playlist's URLs.</summary>
    public static string SessionId(this LiveChannelStreamService.LivePlaylist playlist)
    {
        Assert.Equal(LiveChannelStreamService.PlaylistStatus.Ready, playlist.Status);
        var line = playlist.Content!.Split('\n').First(l => l.Contains("seg", StringComparison.Ordinal) && !l.StartsWith('#'));
        return line[..line.IndexOf('/')];
    }

    public static async Task Eventually(Func<bool> condition, string what)
    {
        for (var i = 0; i < 200; i++)
        {
            if (condition()) return;
            await Task.Delay(25);
        }

        Assert.Fail("Did not happen in time: " + what);
    }
}
