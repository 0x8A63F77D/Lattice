using System.Diagnostics;

namespace Lattice.PerfHarness;

internal sealed class ToolProcess : IAsyncDisposable
{
    public Process Process { get; }
    private readonly Task _stdout;
    private readonly Task _stderr;
    private readonly FileStream _output;
    private readonly FileStream _error;

    public ToolProcess(string executable, IEnumerable<string> arguments, string directory, string logPrefix,
        string? drainDirectory = null)
    {
        _output = OpenLog(logPrefix + ".stdout.log");
        _error = OpenLog(logPrefix + ".stderr.log");
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Keep an owned stdin pipe open: background diagnostic tools must not
            // consume the user's terminal keys or inherit an already-closed stdin.
            RedirectStandardInput = true,
        };
        if (drainDirectory is not null)
            info.Environment[DrainResult.DirectoryVariable] = drainDirectory;
        else
            info.Environment.Remove(DrainResult.DirectoryVariable);
        foreach (string arg in arguments) info.ArgumentList.Add(arg);
        try { Process = Process.Start(info) ?? throw new IOException($"Failed to start {executable}."); }
        catch { _output.Dispose(); _error.Dispose(); throw; }
        _stdout = Process.StandardOutput.BaseStream.CopyToAsync(_output);
        _stderr = Process.StandardError.BaseStream.CopyToAsync(_error);
    }

    private static FileStream OpenLog(string path) => new(path, new FileStreamOptions
    {
        Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.ReadWrite,
        BufferSize = 1, Options = FileOptions.Asynchronous,
    });

    public async Task WaitAsync(CancellationToken ct)
    {
        await Process.WaitForExitAsync(ct);
        await Task.WhenAll(_stdout, _stderr);
        await _output.FlushAsync(ct);
        await _error.FlushAsync(ct);
    }

    public void Stop()
    {
        if (!Process.HasExited) Process.Kill(entireProcessTree: true);
    }

    public async ValueTask DisposeAsync()
    {
        Stop();
        await WaitAsync(CancellationToken.None);
        Process.Dispose();
        await _output.DisposeAsync();
        await _error.DisposeAsync();
    }
}
