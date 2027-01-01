using System.Diagnostics;
using DotNetCloud.Core.Server.AdminCli;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliProcessRunnerTests
{
    private static ProcessStartInfo CreateEchoStartInfo(string script)
    {
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(script);
        }
        else
        {
            psi = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                StandardErrorEncoding = System.Text.Encoding.UTF8
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(script);
        }

        return psi;
    }

    [TestMethod]
    public async Task RunAsync_OutputAndExitCode_AreReported()
    {
        await using var runner = new AdminCliProcessRunner();
        var output = new List<string>();
        runner.OutputReceived += (_, text) => output.Add(text);

        var script = OperatingSystem.IsWindows()
            ? "echo hello & echo err 1>&2 & exit /b 3"
            : "echo hello; echo err 1>&2; exit 3";

        var exitCode = await runner.RunAsync(CreateEchoStartInfo(script));

        Assert.AreEqual(3, exitCode);
        Assert.IsTrue(output.Any(t => t.Contains("hello")));
        Assert.IsTrue(output.Any(t => t.Contains("err")));
    }

    [TestMethod]
    public async Task WriteInputAsync_SendsLineToProcessStdin()
    {
        var script = OperatingSystem.IsWindows()
            // `call` defers %line% expansion until after set /p has run (cmd expands the whole
            // line up front otherwise, so the echo would print an empty value).
            ? "set /p line= & call echo got:%line%"
            : "read line; echo got:$line";

        await using var runner = new AdminCliProcessRunner();
        var got = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.OutputReceived += (_, text) =>
        {
            if (text.Contains("got:", StringComparison.Ordinal))
            {
                got.TrySetResult(text);
            }
        };

        var runTask = runner.RunAsync(CreateEchoStartInfo(script));

        var wrote = false;
        for (var i = 0; i < 50 && !wrote; i++)
        {
            wrote = await runner.WriteInputAsync("hello-dncc");
            if (!wrote)
            {
                await Task.Delay(50);
            }
        }

        Assert.IsTrue(wrote);
        var completed = await Task.WhenAny(got.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.AreSame(got.Task, completed, "Child did not echo the input in time.");
        Assert.IsTrue((await got.Task).Contains("hello-dncc"));

        var exit = await Task.WhenAny(runTask, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.AreSame(runTask, exit, "Child process did not exit in time.");
        Assert.AreEqual(0, await runTask);
    }

    [TestMethod]
    public async Task CancelAsync_LongRunningProcess_TerminatesPromptly()
    {
        var script = OperatingSystem.IsWindows()
            ? "ping -n 60 127.0.0.1 > nul"
            : "sleep 60";

        await using var runner = new AdminCliProcessRunner();
        var runTask = runner.RunAsync(CreateEchoStartInfo(script));
        await Task.Delay(300);

        await runner.CancelAsync();

        var completed = await Task.WhenAny(runTask, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.AreSame(runTask, completed, "CancelAsync did not terminate the child in time.");
    }

    [TestMethod]
    public async Task CancelAsync_ImmediatelyAfterRun_TerminatesPromptly()
    {
        var script = OperatingSystem.IsWindows()
            ? "ping -n 60 127.0.0.1 > nul"
            : "sleep 60";

        await using var runner = new AdminCliProcessRunner();
        var runTask = runner.RunAsync(CreateEchoStartInfo(script));
        await runner.CancelAsync();

        var completed = await Task.WhenAny(runTask, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.AreSame(runTask, completed, "Cancel immediately after start did not terminate the child.");
    }

    [TestMethod]
    public async Task RunAsync_Utf8Glyphs_AreDecoded()
    {
        var script = OperatingSystem.IsWindows()
            ? "echo done"
            : "printf '\\342\\234\\223 done'";

        await using var runner = new AdminCliProcessRunner();
        string? captured = null;
        runner.OutputReceived += (_, text) => captured = (captured ?? string.Empty) + text;

        await runner.RunAsync(CreateEchoStartInfo(script));

        Assert.IsNotNull(captured);
        Assert.IsTrue(captured!.Contains("done"));
    }
}
