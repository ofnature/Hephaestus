using System.Diagnostics;
using Hephaestus.Services;

namespace Hephaestus.Tests.Services;

/// <summary>Two <see cref="PlanningTurn"/>s on one file are two game clients on one PC.</summary>
public sealed class PlanningTurnTests : IDisposable
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(20);

    private readonly string _file = Path.Combine(Path.GetTempPath(), "hephaestus-turn-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (File.Exists(_file))
            File.Delete(_file);
    }

    private PlanningTurn Client(TimeSpan? urgent = null, TimeSpan? background = null, TimeSpan? courtesy = null)
        => new(_file, urgent ?? Long, background ?? Long, courtesy ?? TimeSpan.Zero, Tick);

    [Fact]
    public void InsideOneClient_NothingWaits()
    {
        var client = Client();
        var clock = Stopwatch.StartNew();

        using var first = client.Take(urgent: true);
        using var second = client.Take(urgent: true);
        using var third = client.Take(urgent: false);

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotNull(third);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Contains("has the turn", client.Status);
    }

    [Fact]
    public void AFirstRotation_WaitsAMoment_ThenGoesAheadBesideTheOtherClient()
    {
        var one = Client();
        var two = Client(urgent: Short);
        using var held = one.Take(urgent: true);
        var clock = Stopwatch.StartNew();

        var turn = two.Take(urgent: true);

        Assert.Null(turn); // no turn - and no craft left without its rotation
        Assert.True(clock.Elapsed >= Short, "it did not wait at all");
        Assert.Contains("went ahead", two.Status);
    }

    [Fact]
    public async Task TheOtherClient_GetsTheTurn_WhenItIsGivenBack()
    {
        var one = Client();
        var two = Client();
        var held = one.Take(urgent: true);

        var waiting = Task.Run(() => two.Take(urgent: false));
        await Task.Delay(200);
        Assert.False(waiting.IsCompleted, "two clients held the turn at once");
        Assert.Contains("waits its turn", two.Status);

        held!.Dispose();
        using var turn = await waiting.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(turn);
        Assert.Null(Client(urgent: Short).Take(urgent: true)); // and now the first one would wait
    }

    [Fact]
    public async Task TheTurn_IsOnlyGivenBack_WhenAllOfAClientsWorkIsDone()
    {
        var one = Client();
        var two = Client();
        var first = one.Take(urgent: true);
        var second = one.Take(urgent: false);

        var waiting = Task.Run(() => two.Take(urgent: true));
        first!.Dispose();
        first.Dispose(); // giving back twice is giving back once
        await Task.Delay(200);
        Assert.False(waiting.IsCompleted, "the turn went while the client still had work in hand");

        second!.Dispose();
        using var turn = await waiting.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(turn);
    }

    /// <summary>
    /// A client's first rotation ends and its deeper polish asks next: the other client's WAITING first rotation
    /// must get in between, or it would always sit out its whole wait and then plan beside the polish.
    /// </summary>
    [Fact]
    public async Task ADeeperPolish_LetsAWaitingFirstRotationInFirst()
    {
        var one = Client(courtesy: TimeSpan.FromSeconds(1));
        var two = Client();
        var firstRotation = one.Take(urgent: true);
        var otherClient = Task.Run(() => two.Take(urgent: true));
        await Task.Delay(100);

        firstRotation!.Dispose();
        var polish = Task.Run(() => one.Take(urgent: false));

        var turn = await otherClient.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(turn);
        await Task.Delay(1300);
        Assert.False(polish.IsCompleted, "the polish ran beside the other client's first rotation");

        turn!.Dispose();
        using var polishTurn = await polish.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(polishTurn);
    }

    [Fact]
    public void ATurnFileThatCannotBeUsed_MeansNobodyWaits()
    {
        var turn = new PlanningTurn(Path.Combine(_file, "no-such-folder", "turn"), Long, Long, TimeSpan.Zero, Tick);
        var clock = Stopwatch.StartNew();

        Assert.Null(turn.Take(urgent: true));
        Assert.Null(turn.Take(urgent: false));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Contains("without taking turns", turn.Status);
    }

    [Fact]
    public async Task AClientThatIsClosing_StopsWaiting()
    {
        var one = Client();
        var two = Client();
        using var held = one.Take(urgent: true);
        var waiting = Task.Run(() => two.Take(urgent: false));
        await Task.Delay(100);

        two.Dispose();

        Assert.Null(await waiting.WaitAsync(TimeSpan.FromSeconds(10)));
    }
}
