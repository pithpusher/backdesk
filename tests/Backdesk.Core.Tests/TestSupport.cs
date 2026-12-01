using Backdesk.Core;

namespace Backdesk.Core.Tests;

internal sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    public void Advance(double seconds) => UtcNow = UtcNow.AddSeconds(seconds);
}

internal sealed class TempDir : IDisposable
{
    public TempDir() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "backdesk-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, true);
        }
        catch (IOException)
        {
        }
    }
}

internal static class Assertions
{
    public static async Task<BackdeskError> ThrowsCode(string code, Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<BackdeskException>(action);
        Assert.Equal(code, ex.Code);
        return ex.Error;
    }

    public static BackdeskError ThrowsCode(string code, Action action)
    {
        var ex = Assert.Throws<BackdeskException>(action);
        Assert.Equal(code, ex.Code);
        return ex.Error;
    }
}
