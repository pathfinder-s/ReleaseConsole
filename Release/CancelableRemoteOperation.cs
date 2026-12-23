namespace PlantUMESReleaseConsole;

public static class CancelableRemoteOperation
{
    public static async Task<T> RunAsync<T>(Func<T> body, Action cancel, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var workTask = Task.Run(body, CancellationToken.None);
        _ = workTask.ContinueWith(
            task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        var cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() =>
        {
            cancellationObserved.TrySetResult(true);
            try
            {
                cancel();
            }
            catch
            {
            }
        });

        var completed = await Task.WhenAny(workTask, cancellationObserved.Task);
        if (completed == cancellationObserved.Task)
        {
            throw new OperationCanceledException(token);
        }

        var result = await workTask;
        if (cancellationObserved.Task.IsCompleted || token.IsCancellationRequested)
        {
            throw new OperationCanceledException(token);
        }

        return result;
    }
}
