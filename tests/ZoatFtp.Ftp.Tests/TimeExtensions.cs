using Microsoft.Extensions.Time.Testing;

namespace ZoatFtp.Ftp.Tests;

internal static class TimeExtensions
{
    /// <summary>
    /// Moves the fake clock forward in steps until <paramref name="task"/> finishes. A timeout source created after one
    /// step still fires on a later one, so the test does not depend on exactly when the code under test starts waiting.
    /// </summary>
    public static async Task AdvanceUntilCompletedAsync(this FakeTimeProvider time, Task task, TimeSpan step)
    {
        for (var i = 0; i < 200_000 && !task.IsCompleted; i++)
        {
            time.Advance(step);
            await Task.Yield();
        }
    }
}
