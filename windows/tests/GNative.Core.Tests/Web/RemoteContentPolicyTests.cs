using GNative.Core.Model;
using GNative.Core.Web;

namespace GNative.Core.Tests.Web;

/// <summary>Port of Swift <c>RemoteContentPolicyTests</c> (the table also lives in <c>shared/vectors/web-csp.json</c>).</summary>
public sealed class RemoteContentPolicyTests
{
    [Fact]
    public void InboxLoadsImages() =>
        Assert.Equal(RemoteContent.ImagesAllowed, RemoteContentPolicy.Mode([SystemLabel.Inbox], "Inbox", preventRemoteImages: false));

    [Fact]
    public void SpamLabelBlocks() =>
        Assert.Equal(RemoteContent.Blocked, RemoteContentPolicy.Mode([SystemLabel.Spam], preventRemoteImages: false));

    [Fact]
    public void SpamMailboxNameBlocksWhenLabelsAreUnknown() =>
        Assert.Equal(RemoteContent.Blocked, RemoteContentPolicy.Mode([], "Spam", preventRemoteImages: false));

    [Fact]
    public void AllMailWithSpamLabelBlocks() =>
        Assert.Equal(RemoteContent.Blocked, RemoteContentPolicy.Mode(["CATEGORY_UPDATES", SystemLabel.Spam], "All Mail", preventRemoteImages: false));

    [Fact]
    public void AllMailWithoutSpamLoads() =>
        Assert.Equal(RemoteContent.ImagesAllowed, RemoteContentPolicy.Mode(["CATEGORY_UPDATES"], "All Mail", preventRemoteImages: false));

    [Fact]
    public void PreferenceOffBlocksEverywhere()
    {
        Assert.Equal(RemoteContent.Blocked, RemoteContentPolicy.Mode([SystemLabel.Inbox], "Inbox", preventRemoteImages: true));
        Assert.Equal(RemoteContent.Blocked, RemoteContentPolicy.Mode([], "All Mail", preventRemoteImages: true));
    }

    [Fact]
    public void TrackersStayBlockedEvenWhenImagesLoad() =>
        Assert.Contains(ContentRules.BlockTrackersId, ContentRules.Lists(RemoteContent.ImagesAllowed).Select(list => list.Id));
}
