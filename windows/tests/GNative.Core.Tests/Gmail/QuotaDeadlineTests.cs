using GNative.Core.Gmail;
using static GNative.Core.Tests.Gmail.TestHelpers;

namespace GNative.Core.Tests.Gmail;

/// <summary>Ports <c>QuotaDeadlineTests.swift</c>: a call never waits for the quota for good, and a refused call does not spend the budget.</summary>
public class QuotaDeadlineTests
{
    [Fact]
    public async Task ARequestFarBeyondTheBudgetFailsAtOnceWithoutSpendingIt()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        var error = await Fails(() => governor.AcquireAsync(100_000));
        Assert.Equal(GmailErrorKind.QuotaTimeout, error.Kind);
        Assert.Equal(0, fake.Time);

        // The refused call reserved nothing: a normal one still goes straight through.
        await governor.AcquireAsync(40);
        Assert.Empty(fake.Sleeps);
    }

    [Fact]
    public async Task ARequestJustWithinTheWaitStillGoesThrough()
    {
        var fake = new FakeClock();
        var governor = new QuotaGovernor(QuotaConfig.Production, fake.Clock);
        await governor.AcquireAsync(5_000);
        Assert.True(fake.Time > 30 && fake.Time < QuotaGovernor.MaxWait);
    }
}
