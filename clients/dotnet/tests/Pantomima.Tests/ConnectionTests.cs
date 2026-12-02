using Xunit;

namespace Pantomima.Tests;

public sealed class ConnectionTests
{
    [Fact]
    public async Task Explains_a_missing_driver()
    {
        var e = await Assert.ThrowsAsync<PantomimaException>(
            () => Desktop.ConnectAsync(new() { Backend = Backend.Mock, Fixture = Repo.Notepad, DriverPath = "/no/such/pantomima-driver" }));
        Assert.Equal(ErrorKind.Driver, e.Kind);
        Assert.Contains("cargo build", e.Hint, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_why_the_driver_exited()
    {
        var e = await Assert.ThrowsAsync<PantomimaException>(
            () => Desktop.ConnectAsync(new() { Backend = Backend.Mock, Fixture = Repo.Path("fixtures", "no-such-fixture.json") }));
        Assert.Equal(ErrorKind.Driver, e.Kind);
        Assert.StartsWith("pantomima-driver exited:", e.Message, StringComparison.Ordinal);
        Assert.Contains("no-such-fixture.json", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_requests_after_dispose()
    {
        var desktop = await Desktop.ConnectAsync(new() { Backend = Backend.Mock, Fixture = Repo.Notepad });
        await desktop.DisposeAsync();
        var e = await Assert.ThrowsAsync<PantomimaException>(() => desktop.WindowsAsync());
        Assert.Equal(ErrorKind.Driver, e.Kind);
        await desktop.DisposeAsync(); // Twice is fine.
    }

    [Fact]
    public async Task Sends_requests_concurrently()
    {
        await using var desktop = await Desktop.ConnectAsync(new() { Backend = Backend.Mock, Fixture = Repo.Notepad });
        var counts = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => desktop.GetByRole(Role.Button).CountAsync()));
        Assert.All(counts, c => Assert.Equal(5, c));
    }
}
