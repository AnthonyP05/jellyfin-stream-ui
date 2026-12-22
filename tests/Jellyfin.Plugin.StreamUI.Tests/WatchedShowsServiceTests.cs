using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.StreamUI.Services;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.StreamUI.Tests;

public class WatchedShowsServiceTests
{
    private readonly User _viewer = new("viewer", "auth", "reset");
    private readonly Dictionary<Guid, string> _showOfEpisode = [];
    private readonly Dictionary<Guid, bool> _played = []; // the episodes the viewer can see
    private readonly ApiStub<ILibraryManager> _library;

    public WatchedShowsServiceTests()
    {
        _viewer.AddDefaultPermissions();
        _viewer.AddDefaultPreferences();
        _library = ApiStub<ILibraryManager>.New().On(nameof(ILibraryManager.GetItemIds), args =>
        {
            var query = (InternalItemsQuery)args[0]!;
            Assert.Same(_viewer, query.User);
            return _played.Where(e => e.Value == query.IsPlayed)
                .Where(e => query.SeriesPresentationUniqueKey is not { } show || _showOfEpisode[e.Key] == show)
                .Select(e => e.Key).Take(query.Limit ?? int.MaxValue).ToList();
        });
    }

    [Theory]
    [InlineData("played played", true)]
    [InlineData("played unplayed", false)]
    [InlineData("unplayed unplayed", false)] // also when Jellyfin itself can't count them
    [InlineData("played hidden", true)] // nothing left that this user could watch
    [InlineData("hidden hidden", false)]
    [InlineData("", false)]
    public void ShowIsWatchedWhenEveryEpisodeIs(string episodes, bool expected)
    {
        AddShow("First Show", episodes);
        AddShow("Watched Show", "played");
        AddShow("New Show", "unplayed");
        var service = new WatchedShowsService(_library.Object);

        Assert.Equal(expected, service.IsWatched(_viewer, new Series { PresentationUniqueKey = "First Show" }));
        Assert.Equal(expected ? ["First Show", "Watched Show"] : ["Watched Show"], service.GetWatched(_viewer, _showOfEpisode).Order());
    }

    [Fact]
    public void EpisodesThatAreNotInTheCatalogYetDontMatter()
    {
        AddShow("First Show", "played");
        _played[Guid.NewGuid()] = true;
        _played[Guid.NewGuid()] = false;

        Assert.Equal(["First Show"], new WatchedShowsService(_library.Object).GetWatched(_viewer, _showOfEpisode));
    }

    [Fact]
    public void UserWithoutWatchedEpisodesTakesOneQuery()
    {
        AddShow("First Show", "unplayed");

        Assert.Empty(new WatchedShowsService(_library.Object).GetWatched(_viewer, _showOfEpisode));
        Assert.Single(_library.Calls);
    }

    private void AddShow(string name, string episodes)
    {
        foreach (var state in episodes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var id = Guid.NewGuid();
            _showOfEpisode[id] = name;
            if (state != "hidden") _played[id] = state == "played";
        }
    }
}
