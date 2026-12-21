using System;
using System.Threading.Tasks;

namespace OracleTracer.Tests.Support;

internal static class TestWait
{
    public static async Task<T> WithTimeout<T>(Task<T> task, int milliseconds)
    {
        Task completed = await Task.WhenAny(task, Task.Delay(milliseconds));
        if (!ReferenceEquals(completed, task))
        {
            throw new Exception("Timed out waiting for task.");
        }

        return await task;
    }

    public static async Task WithTimeout(Task task, int milliseconds)
    {
        Task completed = await Task.WhenAny(task, Task.Delay(milliseconds));
        if (!ReferenceEquals(completed, task))
        {
            throw new Exception("Timed out waiting for task.");
        }

        await task;
    }
}
