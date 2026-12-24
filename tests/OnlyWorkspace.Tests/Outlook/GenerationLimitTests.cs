using OnlyWorkspace.Outlook.UI;

namespace OnlyWorkspace.Tests;

/// <summary>
/// The cap is a cancellation timer on the thread pool. Run in parallel with the whole suite on net48, the pool
/// saturates and the 50 ms timer fired more than 5 s late. The class runs on its own, as in <see cref="NerTimingCollection"/>.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class GenerationLimitCollection
{
    public const string Name = "Generation limit timing";
}

/// <summary>#45: the overall time cap of a generation tells its own expiry from a stop by the user.</summary>
[Collection(GenerationLimitCollection.Name)]
public sealed class GenerationLimitTests
{
    [Fact]
    public async Task Cap_WhenTheTimeRunsOut_IsExpiredAndCancels()
    {
        using var limit = GenerationLimit.Start(CancellationToken.None, TimeSpan.FromMilliseconds(50));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(5000, limit.Token));
        Assert.True(limit.Expired);
        Assert.Contains("600", GenerationLimit.Start(CancellationToken.None).Timeout().Message);
    }

    [Fact]
    public void Cap_WhenTheUserStops_IsNotExpired()
    {
        using var user = new CancellationTokenSource();
        using var limit = GenerationLimit.Start(user.Token);
        user.Cancel();
        Assert.True(limit.Token.IsCancellationRequested);
        Assert.False(limit.Expired);
    }

    [Fact]
    public void Cap_WhenNothingHappens_IsNotExpired()
    {
        using var limit = GenerationLimit.Start(CancellationToken.None);
        Assert.False(limit.Expired);
    }
}
