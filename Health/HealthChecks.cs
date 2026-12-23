using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace PlantUMESReleaseConsole;

internal static class HealthChecks
{
    public static async Task RunAsync(IReadOnlyList<HealthTarget> targets,
        Func<HealthTarget, CancellationToken, Task<HealthResult>> check,
        Action<HealthTarget, HealthResult> report, CancellationToken token)
    {
        using var slots = new SemaphoreSlim(4);
        await Task.WhenAll(targets.Select(RunOneAsync));

        async Task RunOneAsync(HealthTarget target)
        {
            await slots.WaitAsync(token);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                HealthResult result;
                try
                {
                    result = await Task.Run(() => check(target, timeout.Token), timeout.Token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    // 不把驱动或 SSH 的原始异常带到界面和剪贴板。
                    result = new HealthResult(HealthReading.Unknown(), HealthReading.Unknown(
                        ex is OperationCanceledException or TimeoutException ? "检查超时" : "检查失败"));
                }
                token.ThrowIfCancellationRequested();
                report(target, result);
            }
            finally
            {
                slots.Release();
            }
        }
    }

    public static async Task<HealthResult> CheckAsync(HealthTarget target, CancellationToken token)
    {
        var ssh = target.Ssh;
        if (target.Database is { } database)
        {
            // DB 的 SSH 是可选项，认证失败时仍保留数据库查询结果。
            var result = await DatabaseChecks.ReadAsync(database, token);
            if (ssh == null) return result;
            var status = await WithSshAsync(ssh, async (client, ct) =>
            {
                if (result.Database is { ArchiveDirectory: { } path } db)
                    await ServiceChecks.ReadDiskAsync(client, db, path, ct);
                return new HealthResult(Connected, result.State);
            }, token);
            return result with { Ssh = status.Ssh };
        }
        if (ssh == null) return new HealthResult(HealthReading.Skipped, HealthReading.Unknown());
        return await WithSshAsync(ssh, (client, ct) => ServiceChecks.ReadAsync(client, target, ct), token);
    }

    internal static readonly HealthReading Connected = new("已连接", HealthLevel.Normal);

    private static async Task<HealthResult> WithSshAsync(SshConfig ssh,
        Func<SshClient, CancellationToken, Task<HealthResult>> read, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(ssh.Host) || string.IsNullOrWhiteSpace(ssh.Username) ||
            string.IsNullOrEmpty(ssh.Password) || ssh.Port is < 1 or > 65535)
            return new HealthResult(HealthReading.Unknown("配置不全"), HealthReading.Unknown());

        using var client = new SshClient(ssh.Host, ssh.Port, ssh.Username, ssh.Password);
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(10);
        try
        {
            await client.ConnectAsync(token);
            return await read(client, token);
        }
        catch (Exception ex) when (ex is SshException or SocketException or IOException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            var message = ex switch
            {
                SshAuthenticationException => "认证失败",
                SshOperationTimeoutException or TimeoutException => "超时",
                _ => "连接失败"
            };
            return client.IsConnected
                ? new HealthResult(Connected, HealthReading.Unknown("查询失败"))
                : new HealthResult(new HealthReading(message, HealthLevel.Error), HealthReading.Unknown());
        }
    }
}
