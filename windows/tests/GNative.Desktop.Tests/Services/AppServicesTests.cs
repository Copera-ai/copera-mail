using GNative.Core.Accounts;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;
using GNative.Desktop.Mail;
using GNative.Desktop.Services;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Tests.Services;

/// <summary>Ported from AppServicesTests, AccountsTests, ActionsAndNotificationsTests, NotifyOtherAccountTests, SignInCancelTests and StuckFooterTests (GNAppCore).</summary>
public class AppServicesTests
{
    [Fact]
    public async Task StartSyncsTheAccountAndCountsItsUnreadInbox()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 3);
        Assert.True(await rig.InboxHasAsync(3));
        var rail = await rig.Services.RailAccountsAsync();
        var item = Assert.Single(rail);
        Assert.Equal(rig.Id, item.Id);
        Assert.Equal(3, item.Unread);
    }

    [Fact]
    public async Task AnAccountWithoutACredentialIsSignInExpiredAndDoesNotSync()
    {
        await using var rig = await ServiceRig.CreateAsync(withCredential: false);
        var item = Assert.Single(await rig.Services.RailAccountsAsync());
        Assert.Equal(AccountConnection.SignInExpired, item.Connection);
        await Task.Delay(150);
        Assert.Empty(rig.Gmail.Calls);
    }

    [Fact]
    public async Task RemovingAnAccountIsLocalAndLeavesTheMailboxAlone()
    {
        await using var rig = await ServiceRig.CreateAsync();
        Assert.True(await rig.InboxHasAsync(3));
        await rig.Services.RemoveAccountAsync(rig.Id);
        Assert.Empty(await rig.Store.GetAccountsAsync());
        Assert.Null(rig.Credentials.Load(rig.Account.Email));
        Assert.True(rig.Gmail.Exists(rig.Messages[0]));
        Assert.Empty(rig.Services.OrderedAccounts());
    }

    [Fact]
    public async Task RemovingAnAccountPrunesItFromTheViews()
    {
        await using var rig = await ServiceRig.CreateAsync();
        var second = new Account("bob@example.test", "Bob Test", 1);
        await rig.Store.SaveAccountAsync(second);
        _ = rig.Services.Preferences.Views.Create("Both", [rig.Id, second.Id], [rig.Id, second.Id]);
        await rig.Services.RemoveAccountAsync(rig.Id);
        Assert.Empty(rig.Services.Views());
    }

    [Fact]
    public async Task ANewMessageNotifiesWithTheAccountInThePayload()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var message = new NewMessage("m1", "t1", "Carol Test", "carol@example.test", "Lunch?", "Noon works.", "Noon works.", DateTimeOffset.UtcNow);
        await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.NewMessages([message])));
        var posted = Assert.Single(rig.Center.Posted);
        Assert.Equal(rig.Id, posted.Payload.Account);
        Assert.Equal("t1", posted.Payload.ThreadId);
        Assert.Equal("Carol Test", posted.Title);
    }

    [Fact]
    public async Task NotificationsOfAnAccountSwitchedOffDoNotPost()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        rig.Services.Preferences.SetNotificationsEnabled(false, rig.Id);
        var message = new NewMessage("m1", "t1", "Carol Test", "carol@example.test", "Lunch?", "Noon works.", "Noon works.", DateTimeOffset.UtcNow);
        await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.NewMessages([message])));
        Assert.Empty(rig.Center.Posted);
    }

    [Fact]
    public async Task ANotificationForAnotherAccountNeverNavigatesToTheOpenOne()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var other = new Account("bob@example.test", "Bob Test", 1);
        await rig.Store.SaveAccountAsync(other);
        var intent = await rig.Services.HandleAsync(NotificationActions.Default, new NotificationPayload(rig.Id, SystemLabel.Inbox, "t9"));
        Assert.NotNull(intent);
        Assert.Equal(rig.Id, intent.Account);
        Assert.Equal("t9", intent.Thread);
    }

    [Fact]
    public async Task TheArchiveButtonOfANotificationArchivesThatThreadOnly()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 2);
        Assert.True(await rig.InboxHasAsync(2));
        var threads = (await rig.Store.GetThreadsAsync(StoreMailbox.ForLabel(rig.Id, SystemLabel.Inbox), 10)).Threads;
        var target = threads[0].Id;
        _ = await rig.Services.HandleAsync(NotificationActions.Archive, new NotificationPayload(rig.Id, SystemLabel.Inbox, target));
        var left = (await rig.Store.GetThreadsAsync(StoreMailbox.ForLabel(rig.Id, SystemLabel.Inbox), 10)).Threads;
        Assert.DoesNotContain(left, thread => thread.Id == target);
        Assert.Single(left);
    }

    [Fact]
    public async Task APayloadOfAnUnknownAccountDoesNothing()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var intent = await rig.Services.HandleAsync(NotificationActions.Default, new NotificationPayload(new AccountId("gone"), SystemLabel.Inbox, "t"));
        Assert.Null(intent);
    }

    [Fact]
    public async Task ConnectingANewInboxStoresTheCredentialAndAddsTheAccount()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var account = await rig.Services.CreateConnector().ConnectAsync(" Bob@Example.test ", "abcd efgh ijkl mnop");
        Assert.Equal("bob@example.test", account.Email);
        Assert.Equal("abcdefghijklmnop", rig.Credentials.Load("bob@example.test"));
        Assert.Equal(2, (await rig.Store.GetAccountsAsync()).Count);
        Assert.Equal(2, rig.Services.OrderedAccounts().Count);
    }

    [Fact]
    public async Task ConnectingAnAddressThatIsAlreadyHereReconnectsItInsteadOfAddingASecondAccount()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var account = await rig.Services.CreateConnector().ConnectAsync(rig.Account.Email.ToUpperInvariant(), "abcd efgh ijkl mnop");
        Assert.Equal(rig.Id, account.Id);
        Assert.Single(await rig.Store.GetAccountsAsync());
    }

    [Fact]
    public async Task AFailedVerificationStoresNothing()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        rig.Connector.Failure = AccountConnectorError.WrongPassword;
        var failure = await Assert.ThrowsAsync<AccountConnectorException>(() => rig.Services.CreateConnector().ConnectAsync("bob@example.test", "abcd efgh ijkl mnop"));
        Assert.Equal(AccountConnectorError.WrongPassword, failure.Error);
        Assert.Null(rig.Credentials.Load("bob@example.test"));
        Assert.Single(await rig.Store.GetAccountsAsync());
    }

    [Fact]
    public async Task UpdatingThePasswordKeepsTheAccountAndSavesTheNewCredential()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        Assert.True(await rig.InboxHasAsync(1));
        await rig.Services.UpdateAppPasswordAsync(rig.Id, "wxyz wxyz wxyz wxyz");
        Assert.Equal("wxyzwxyzwxyzwxyz", rig.Credentials.Load(rig.Account.Email));
        Assert.Single(await rig.Store.GetAccountsAsync());
        Assert.True(await rig.InboxHasAsync(1));
    }

    [Fact]
    public async Task AWrongNewPasswordIsRefusedAndTheOldOneStays()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 1);
        rig.Connector.Failure = AccountConnectorError.WrongPassword;
        await Assert.ThrowsAsync<AccountConnectorException>(() => rig.Services.UpdateAppPasswordAsync(rig.Id, "wxyz wxyz wxyz wxyz"));
        Assert.Equal("abcdefghijklmnop", rig.Credentials.Load(rig.Account.Email));
    }

    [Fact]
    public async Task ReorderingNeedsExactlyTheCurrentAccountsAndSavesTheOrder()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        var second = new Account("bob@example.test", "Bob Test", 1);
        await rig.Store.SaveAccountAsync(second);
        await Assert.ThrowsAsync<AppServicesException>(() => rig.Services.ReorderAsync([second.Id, new AccountId("nope")]));
        Assert.Equal([rig.Id], rig.Services.OrderedAccounts().Select(account => account.Id));
    }

    [Fact]
    public async Task TheFooterSaysSyncingOnlyWhileTheAccountShowsLifeAndNeverForever()
    {
        var time = new Microsoft.Extensions.Time.Testing.ManualTimeProviderStub();
        await using var rig = await ServiceRig.CreateAsync(threads: 0, time: time, staleAfter: TimeSpan.FromSeconds(30));
        await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.Status(new AccountSyncStatus.Syncing())));
        Assert.Equal(SyncStatusKind.Syncing, rig.Services.AggregateStatus().Kind);
        time.Advance(TimeSpan.FromSeconds(31));
        Assert.NotEqual(SyncStatusKind.Syncing, rig.Services.AggregateStatus().Kind);
    }

    [Fact]
    public async Task AllAccountsOfflineShowsOfflineAndAFailureShowsItsMessage()
    {
        await using var rig = await ServiceRig.CreateAsync(threads: 0);
        await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.Status(new AccountSyncStatus.Offline(null))));
        Assert.Equal(SyncStatusKind.Offline, rig.Services.AggregateStatus().Kind);
        await rig.Services.HandleAsync(new SyncEvent(rig.Id, new SyncEventKind.Status(new AccountSyncStatus.Failed("Gmail refused", false))));
        var failed = rig.Services.AggregateStatus();
        Assert.Equal(SyncStatusKind.Failed, failed.Kind);
        Assert.Equal("Gmail refused", failed.Message);
    }

}
