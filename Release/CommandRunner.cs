using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PlantUMESReleaseConsole;

public sealed class CommandResult
{
    public CommandResult(int exitCode, string output)
    {
        ExitCode = exitCode;
        Output = output;
    }

    public int ExitCode { get; private set; }
    public string Output { get; private set; }
    public bool Success { get { return ExitCode == 0; } }
}

public sealed class CommandRunner
{
    private static readonly Encoding ProcessOutputEncoding;
    private readonly Action<string> _log;

    static CommandRunner()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ProcessOutputEncoding = ResolveProcessOutputEncoding();
    }

    public CommandRunner(Action<string> log)
    {
        _log = log;
    }

    public async Task<CommandResult> RunAsync(string fileName, string arguments, string workingDirectory, CancellationToken token, string? displayArguments = null, IReadOnlyDictionary<string, string>? environment = null, bool logCommand = true)
    {
        if (logCommand) _log(string.Format("> {0} {1}", fileName, displayArguments ?? arguments).TrimEnd());
        var output = new StringBuilder();
        var startFileName = fileName;
        var startArguments = arguments;
        if (IsBatchCommand(fileName))
        {
            startFileName = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
            startArguments = string.Format("/d /s /c \"\"{0}\" {1}\"", fileName, arguments);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = startFileName,
            Arguments = startArguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = ProcessOutputEncoding,
            StandardErrorEncoding = ProcessOutputEncoding
        };

        if (environment != null)
        {
            foreach (var item in environment)
            {
                startInfo.EnvironmentVariables[item.Key] = item.Value;
            }
        }

        using (var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true })
        {
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { Append(output, e.Data); };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { Append(output, e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using (token.Register(delegate { TryKill(process); }))
            {
                await Task.Run(new Action(process.WaitForExit), token);
            }
            return new CommandResult(process.ExitCode, output.ToString());
        }
    }

    private void Append(StringBuilder output, string? line)
    {
        if (line == null) return;
        output.AppendLine(line);
        _log(line);
    }

    private static Encoding ResolveProcessOutputEncoding()
    {
        try
        {
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            }
        }
        catch
        {
        }
        return new UTF8Encoding(false);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill();
        }
        catch
        {
        }
    }

    private static bool IsBatchCommand(string fileName)
    {
        return fileName.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
    }
}
